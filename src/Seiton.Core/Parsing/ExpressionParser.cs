using System.Runtime.CompilerServices;
using static Seiton.Core.Parsing.SpanHelpers;

namespace Seiton.Core.Parsing;

/// <summary>Parses GitHub Actions expression strings (content between <c>${{</c> and <c>}}</c>) into a flat AST.</summary>
public static class ExpressionParser
{
    /// <summary>Parses a GitHub Actions expression (the content between <c>${{</c> and <c>}}</c>) into an AST.</summary>
    public static ExpressionParseResult Parse(ReadOnlySpan<byte> expressionUtf8)
    {
        using var parser = new Parser(expressionUtf8);
        var root = parser.ParseRoot();

        return new ExpressionParseResult(
            RootNode: root,
            Nodes: parser.NodesToArray(),
            Arguments: parser.ArgumentsToArray(),
            Diagnostics: parser.DiagnosticsToArray());
    }

    /// <summary>
    /// Internal fast path: parse expression and validate semantics without allocating
    /// ExpressionNode[] / int[] arrays. Parser uses ArrayPool-backed buffers internally
    /// and passes spans directly to the semantic analyzer.
    /// </summary>
    internal static void ParseAndValidateInline(
        ReadOnlySpan<byte> expressionUtf8,
        TextRange expressionLocation,
        ExpressionValidationContext context,
        List<Diagnostic> diagnostics,
        bool allowStatusCheckFunctions = false)
    {
        using var parser = new Parser(expressionUtf8);
        var root = parser.ParseRoot();

        // Transfer parse diagnostics with location shifting
        var parseDiags = parser.DiagnosticsAsSpan();
        for (var i = 0; i < parseDiags.Length; i++)
        {
            var d = parseDiags[i];
            diagnostics.Add(new Diagnostic(
                d.Severity,
                $"expression parse error: {d.Message}",
                ShiftExpressionLocation(expressionLocation, d.Location.Start, d.Location.Length)));
        }

        // Validate with spans — no array allocation
        if (root >= 0)
        {
            ExpressionSemanticAnalyzer.ValidateInline(
                root,
                parser.NodesAsSpan(),
                parser.ArgsAsSpan(),
                expressionUtf8,
                expressionLocation,
                context,
                diagnostics,
                allowStatusCheckFunctions);
        }
    }

    /// <summary>
    /// PooledBuffer overload: same logic as above but writes to a ref PooledBuffer
    /// for use from the parser hot path (avoids List allocation at the boundary).
    /// </summary>
    internal static void ParseAndValidateInline(
        ReadOnlySpan<byte> expressionUtf8,
        TextRange expressionLocation,
        ExpressionValidationContext context,
        ref PooledBuffer<Diagnostic> diagnostics,
        bool allowStatusCheckFunctions = false)
    {
        using var parser = new Parser(expressionUtf8);
        var root = parser.ParseRoot();

        // Transfer parse diagnostics with location shifting
        var parseDiags = parser.DiagnosticsAsSpan();
        for (var i = 0; i < parseDiags.Length; i++)
        {
            var d = parseDiags[i];
            diagnostics.Add(new Diagnostic(
                d.Severity,
                $"expression parse error: {d.Message}",
                ShiftExpressionLocation(expressionLocation, d.Location.Start, d.Location.Length)));
        }

        // Validate with spans — no array allocation (uses List-based ValidateInline internally)
        if (root >= 0)
        {
            var tempList = threadstaticValidateDiagnostics ??= new List<Diagnostic>();
            tempList.Clear();
            ExpressionSemanticAnalyzer.ValidateInline(
                root,
                parser.NodesAsSpan(),
                parser.ArgsAsSpan(),
                expressionUtf8,
                expressionLocation,
                context,
                tempList,
                allowStatusCheckFunctions);
            for (var i = 0; i < tempList.Count; i++)
            {
                diagnostics.Add(tempList[i]);
            }

            // Cap retained capacity to prevent unbounded growth from pathological expressions
            if (tempList.Capacity > 64)
            {
                threadstaticValidateDiagnostics = new List<Diagnostic>(16);
            }
        }
    }

    [ThreadStatic] private static List<Diagnostic>? threadstaticValidateDiagnostics;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static TextRange ShiftExpressionLocation(TextRange baseLocation, int relativeOffset, int length)
    {
        var safeLength = length <= 0 ? 1 : length;
        return new TextRange(
            Start: baseLocation.Start + relativeOffset,
            Length: safeLength,
            StartLine: baseLocation.StartLine,
            StartColumn: baseLocation.StartColumn + relativeOffset,
            EndLine: baseLocation.EndLine,
            EndColumn: baseLocation.StartColumn + relativeOffset + safeLength - 1);
    }

    // PooledBuffer<T> is now shared — see PooledBuffer.cs

    private ref struct Parser
    {
        // GitHub rejects an expression deeper than this.
        private const int MaxGitHubDepth = 50;

        // Parentheses, calls, indexes, and '!' that the parser can be in at the same time. GitHub does not count
        // parentheses, so only an expression with more than 50 levels of parentheses around nothing is rejected here.
        private const int MaxNesting = 100;

        // The tree of an expression that GitHub accepts in 21,000 characters is at most about 450 deep: 50 levels, each
        // in the balanced part of a chain of 140 operands.
        private const int MaxTreeDepth = 500;

        // A shorter chain keeps the shape of one node for each operator, which the rules were written for.
        private const int MaxLeftDeepOperands = 8;

        private const string TooDeepMessage = "expression is nested too deeply to check";

        private readonly ReadOnlySpan<byte> _text;
        private int _pos;
        private int _nesting;
        private bool _tooDeep;
        private PooledBuffer<ExpressionNode> _nodes;
        private PooledBuffer<int> _args;
        private PooledBuffer<Diagnostic> _diagnostics;

        public Parser(ReadOnlySpan<byte> text)
        {
            _text = text;
            _pos = 0;
            _nodes = new PooledBuffer<ExpressionNode>(16);
            _args = new PooledBuffer<int>(16);
            _diagnostics = new PooledBuffer<Diagnostic>(4);
        }

        public bool End => _pos >= _text.Length;

        /// <summary>Parses the whole expression. The root is -1 when the expression is too deep to walk.</summary>
        public int ParseRoot()
        {
            var root = ParseExpression();
            SkipWhiteSpace();
            if (!End)
            {
                AddError($"unexpected token at position {_pos}");
            }

            return _tooDeep ? -1 : CheckDepth(root);
        }

        private int ParseExpression() => ParseOr();

        private int ParseOr()
        {
            var left = ParseAnd();
            var operands = 1;
            while (Match("||"u8))
            {
                if (operands == MaxLeftDeepOperands)
                {
                    return ParseBalancedChain(left, "||"u8, ExpressionOperator.Or);
                }

                var right = ParseAnd();
                left = AddBinary(left, right, ExpressionOperator.Or);
                operands++;
            }

            return left;
        }

        private int ParseAnd()
        {
            var left = ParseEquality();
            var operands = 1;
            while (Match("&&"u8))
            {
                if (operands == MaxLeftDeepOperands)
                {
                    return ParseBalancedChain(left, "&&"u8, ExpressionOperator.And);
                }

                var right = ParseEquality();
                left = AddBinary(left, right, ExpressionOperator.And);
                operands++;
            }

            return left;
        }

        /// <summary>
        /// Parses the rest of a long chain of one operator into a balanced tree. A chain of thousands of operands is
        /// valid for GitHub, and a tree with one level for each operand would overflow the stack of each recursive walk.
        /// The operator is associative, so the shape does not change the value.
        /// </summary>
        private int ParseBalancedChain(int left, ReadOnlySpan<byte> token, ExpressionOperator op)
        {
            var rest = new PooledBuffer<int>(16);
            try
            {
                do
                {
                    var operand = op == ExpressionOperator.Or ? ParseAnd() : ParseEquality();
                    if (operand < 0)
                    {
                        // The error is reported here, behind the operand, as in the part before. The tree is built after the
                        // last operand.
                        AddError($"operator '{op}' requires both operands");
                        continue;
                    }

                    rest.Add(operand);
                }
                while (Match(token));

                return rest.Count == 0 ? left : AddBinary(left, BuildBalanced(rest.AsSpan(), op), op);
            }
            finally
            {
                rest.Dispose();
            }
        }

        private int BuildBalanced(ReadOnlySpan<int> operands, ExpressionOperator op)
        {
            if (operands.Length == 1)
            {
                return operands[0];
            }

            var half = operands.Length - (operands.Length / 2);
            var left = BuildBalanced(operands[..half], op);
            var right = BuildBalanced(operands[half..], op);
            return AddBinary(left, right, op);
        }

        /// <summary>
        /// Rejects an expression that GitHub rejects for its depth, or that is too deep for a recursive walk. GitHub
        /// counts each node on the longest path from the root to a leaf, joins a chain of <c>&amp;&amp;</c> or
        /// <c>||</c> into one node, and has no node for a function name or for parentheses.
        /// </summary>
        private int CheckDepth(int root)
        {
            // A path is never longer than the number of nodes, and almost every expression has fewer than 50.
            var count = _nodes.Count;
            if (root < 0 || count <= MaxGitHubDepth)
            {
                return root;
            }

            var rented = count > 128 ? System.Buffers.ArrayPool<int>.Shared.Rent(count * 2) : null;
            try
            {
                Span<int> depths = rented is null ? stackalloc int[256] : rented;
                var gitHub = depths[..count];
                var tree = depths.Slice(count, count);
                var nodes = _nodes.AsSpan();
                var args = _args.AsSpan();

                // A node is added after its operands, so they have lower indexes.
                for (var i = 0; i < count; i++)
                {
                    var node = nodes[i];
                    var gitHubChildren = 0;
                    var treeChildren = 0;
                    if (node.Kind == ExpressionNodeKind.FunctionCall)
                    {
                        treeChildren = Depth(tree, node.Left);
                        for (var a = 0; a < node.ArgCount; a++)
                        {
                            var arg = args[node.ArgStart + a];
                            gitHubChildren = Math.Max(gitHubChildren, Depth(gitHub, arg));
                            treeChildren = Math.Max(treeChildren, Depth(tree, arg));
                        }
                    }
                    else
                    {
                        gitHubChildren = Math.Max(JoinedDepth(gitHub, nodes, node.Left, node), JoinedDepth(gitHub, nodes, node.Right, node));
                        treeChildren = Math.Max(Depth(tree, node.Left), Depth(tree, node.Right));
                    }

                    gitHub[i] = gitHubChildren + 1;
                    tree[i] = treeChildren + 1;
                }

                if (gitHub[root] > MaxGitHubDepth)
                {
                    AddError($"exceeded max expression depth {MaxGitHubDepth}", 0);
                    return -1;
                }

                if (tree[root] > MaxTreeDepth)
                {
                    AddError(TooDeepMessage, 0);
                    return -1;
                }

                return root;
            }
            finally
            {
                if (rented is not null)
                {
                    System.Buffers.ArrayPool<int>.Shared.Return(rented);
                }
            }
        }

        private static int Depth(Span<int> depths, int node) => node >= 0 ? depths[node] : 0;

        // An operand with the same operator joins the chain, so only its operands count.
        private static int JoinedDepth(Span<int> depths, ReadOnlySpan<ExpressionNode> nodes, int child, ExpressionNode parent)
        {
            if (child < 0)
            {
                return 0;
            }

            var isJoined = parent.Kind == ExpressionNodeKind.Binary
                && parent.Operator is ExpressionOperator.And or ExpressionOperator.Or
                && nodes[child].Kind == ExpressionNodeKind.Binary
                && nodes[child].Operator == parent.Operator;
            return isJoined ? depths[child] - 1 : depths[child];
        }

        /// <summary>Counts a level of recursion. Past the limit, each caller returns without a node.</summary>
        private bool TryEnter()
        {
            if (++_nesting <= MaxNesting)
            {
                return true;
            }

            AddError(TooDeepMessage);
            _tooDeep = true;
            return false;
        }

        private int ParseEquality()
        {
            var left = ParseRelational();
            while (true)
            {
                if (Match("=="u8))
                {
                    var right = ParseRelational();
                    left = AddBinary(left, right, ExpressionOperator.Equal);
                    continue;
                }

                if (Match("!="u8))
                {
                    var right = ParseRelational();
                    left = AddBinary(left, right, ExpressionOperator.NotEqual);
                    continue;
                }

                break;
            }

            return left;
        }

        private int ParseRelational()
        {
            var left = ParseUnary();
            while (true)
            {
                if (Match("<="u8))
                {
                    var right = ParseUnary();
                    left = AddBinary(left, right, ExpressionOperator.LessOrEqual);
                    continue;
                }

                if (Match(">="u8))
                {
                    var right = ParseUnary();
                    left = AddBinary(left, right, ExpressionOperator.GreaterOrEqual);
                    continue;
                }

                if (Match("<"u8))
                {
                    var right = ParseUnary();
                    left = AddBinary(left, right, ExpressionOperator.Less);
                    continue;
                }

                if (Match(">"u8))
                {
                    var right = ParseUnary();
                    left = AddBinary(left, right, ExpressionOperator.Greater);
                    continue;
                }

                break;
            }

            return left;
        }

        private int ParseUnary()
        {
            if (Match("!"u8))
            {
                if (!TryEnter())
                {
                    return -1;
                }

                var operand = ParseUnary();
                _nesting--;
                if (operand < 0)
                {
                    AddError("operator '!' requires an operand");
                    return -1;
                }

                return AddNode(new ExpressionNode(ExpressionNodeKind.Unary, operand, -1, 0, 0, default, ExpressionOperator.Not));
            }

            return ParsePrimary();
        }

        private int ParsePrimary()
        {
            SkipWhiteSpace();
            if (End)
            {
                AddError("unexpected end of expression");
                return -1;
            }

            if (Match("("u8))
            {
                if (!TryEnter())
                {
                    return -1;
                }

                var inner = ParseExpression();
                _nesting--;
                if (!Match(")"u8))
                {
                    AddError("missing closing ')' ");
                }

                return inner;
            }

            int expr;
            if (Peek() == '\'')
            {
                expr = ParseStringLiteral();
            }
            else if (Peek() == '"')
            {
                AddError("got unexpected character '\"'; only single quotes are available for string delimiter in expressions");
                // Skip the double-quoted string so we can continue parsing the rest
                _pos++;
                while (!End && Peek() != '"') _pos++;
                if (!End) _pos++;
                return -1;
            }
            else if (IsDigit(Peek()))
            {
                expr = ParseNumberLiteral();
            }
            else if (TryParseIdentifier(out var identifierSlice))
            {
                expr = ParseKeywordOrIdentifier(identifierSlice);
            }
            else
            {
                AddError($"unexpected token '{(char)Peek()}' at position {_pos}");
                _pos++;
                return -1;
            }

            // The calls of a chain such as x()() share one buffer. A stack buffer for each call would stay until the method
            // returns, so a long chain would overflow the stack.
            Span<int> callArgs = stackalloc int[16];
            while (true)
            {
                SkipWhiteSpace();
                if (Match("."u8))
                {
                    if (Match("*"u8))
                    {
                        expr = AddNode(new ExpressionNode(ExpressionNodeKind.WildcardAccess, expr, -1, 0, 0, default, ExpressionOperator.None));
                        continue;
                    }

                    if (!TryParseIdentifier(out var memberSlice))
                    {
                        AddError("member name is missing after '.'");
                        return expr;
                    }

                    expr = AddNode(new ExpressionNode(ExpressionNodeKind.MemberAccess, expr, -1, 0, 0, memberSlice, ExpressionOperator.None));
                    continue;
                }

                if (Match("["u8))
                {
                    SkipWhiteSpace();
                    if (Match("*"u8))
                    {
                        if (!Match("]"u8))
                        {
                            AddError("missing closing ']' after wildcard index");
                        }

                        expr = AddNode(new ExpressionNode(ExpressionNodeKind.WildcardAccess, expr, -1, 0, 0, default, ExpressionOperator.None));
                        continue;
                    }

                    if (!TryEnter())
                    {
                        return -1;
                    }

                    var index = ParseIndexExpression();
                    _nesting--;
                    if (!Match("]"u8))
                    {
                        AddError("missing closing ']' in index access");
                    }

                    if (index >= 0)
                    {
                        expr = AddNode(new ExpressionNode(ExpressionNodeKind.IndexAccess, expr, index, 0, 0, default, ExpressionOperator.None));
                    }

                    continue;
                }

                if (Match("("u8))
                {
                    // Collect this function's direct arguments locally before adding to the
                    // shared Arguments buffer. ParseExpression() for each argument may
                    // recursively parse inner function calls that add their own args.
                    // By deferring the add, ArgStart/ArgCount reflect only this call's args.
                    var directArgs = callArgs;
                    int[]? rentedArgs = null;
                    var directArgCount = 0;
                    if (!TryEnter())
                    {
                        return -1;
                    }

                    SkipWhiteSpace();
                    if (!Match(")"u8))
                    {
                        while (true)
                        {
                            var arg = ParseExpression();
                            if (arg >= 0)
                            {
                                if (directArgCount == directArgs.Length)
                                {
                                    // Rare: a call with more arguments than the buffer. Each argument is checked.
                                    var larger = System.Buffers.ArrayPool<int>.Shared.Rent(directArgs.Length * 2);
                                    directArgs.CopyTo(larger);
                                    if (rentedArgs is not null)
                                    {
                                        System.Buffers.ArrayPool<int>.Shared.Return(rentedArgs);
                                    }

                                    rentedArgs = larger;
                                    directArgs = larger;
                                }

                                directArgs[directArgCount++] = arg;
                            }

                            SkipWhiteSpace();
                            if (Match(")"u8))
                            {
                                break;
                            }

                            if (!Match(","u8))
                            {
                                AddError("expected ',' or ')' in function call");
                                break;
                            }
                        }
                    }

                    _nesting--;

                    // Add this function's args after inner calls have already added theirs.
                    var argStart = _args.Count;
                    for (var i = 0; i < directArgCount; i++)
                    {
                        AddArgument(directArgs[i]);
                    }

                    if (rentedArgs is not null)
                    {
                        System.Buffers.ArrayPool<int>.Shared.Return(rentedArgs);
                    }

                    expr = AddNode(new ExpressionNode(
                        ExpressionNodeKind.FunctionCall,
                        expr,
                        -1,
                        argStart,
                        directArgCount,
                        default,
                        ExpressionOperator.None));
                    continue;
                }

                break;
            }

            return expr;
        }

        private int ParseIndexExpression()
        {
            SkipWhiteSpace();
            if (End)
            {
                AddError("index expression is missing");
                return -1;
            }

            // Allow full expressions as index keys (e.g. secrets[matrix.secret], env[vars.key]).
            // The original limited implementation only supported string/number literals and bare
            // identifiers. Any valid GitHub Actions expression is a valid index operand.
            return ParseExpression();
        }

        private int ParseKeywordOrIdentifier(Utf8Slice identifierSlice)
        {
            var ident = identifierSlice.AsSpan(_text);
            if (ident.SequenceEqual("true"u8))
            {
                return AddNode(new ExpressionNode(ExpressionNodeKind.BooleanLiteral, -1, -1, 0, 0, identifierSlice, ExpressionOperator.None));
            }

            if (ident.SequenceEqual("false"u8))
            {
                return AddNode(new ExpressionNode(ExpressionNodeKind.BooleanLiteral, -1, -1, 0, 0, identifierSlice, ExpressionOperator.None));
            }

            if (ident.SequenceEqual("null"u8))
            {
                return AddNode(new ExpressionNode(ExpressionNodeKind.NullLiteral, -1, -1, 0, 0, identifierSlice, ExpressionOperator.None));
            }

            return AddNode(new ExpressionNode(ExpressionNodeKind.Identifier, -1, -1, 0, 0, identifierSlice, ExpressionOperator.None));
        }

        private int ParseStringLiteral()
        {
            var quote = Peek();
            _pos++;
            var start = _pos;
            while (!End && Peek() != quote)
            {
                if (Peek() == '\\' && _pos + 1 < _text.Length)
                {
                    _pos += 2;
                    continue;
                }

                _pos++;
            }

            var token = new Utf8Slice(start, _pos - start);
            if (!End)
            {
                _pos++;
            }
            else
            {
                AddError("unterminated string literal");
            }

            return AddNode(new ExpressionNode(ExpressionNodeKind.StringLiteral, -1, -1, 0, 0, token, ExpressionOperator.None));
        }

        private int ParseNumberLiteral()
        {
            var start = _pos;
            while (!End && (IsDigit(Peek()) || Peek() == '.'))
            {
                _pos++;
            }

            var token = new Utf8Slice(start, _pos - start);
            return AddNode(new ExpressionNode(ExpressionNodeKind.NumberLiteral, -1, -1, 0, 0, token, ExpressionOperator.None));
        }

        private bool TryParseIdentifier(out Utf8Slice identifierSlice)
        {
            SkipWhiteSpace();
            identifierSlice = default;
            if (End)
            {
                return false;
            }

            var ch = Peek();
            if (!(IsLetter(ch) || ch == '_'))
            {
                return false;
            }

            var start = _pos;
            _pos++;
            while (!End)
            {
                ch = Peek();
                if (!(IsLetter(ch) || IsDigit(ch) || ch == '_' || ch == '-'))
                {
                    break;
                }

                _pos++;
            }

            identifierSlice = new Utf8Slice(start, _pos - start);
            return true;
        }

        private int AddBinary(int left, int right, ExpressionOperator op)
        {
            if (left < 0 || right < 0)
            {
                AddError($"operator '{op}' requires both operands");
                return left >= 0 ? left : right;
            }

            return AddNode(new ExpressionNode(ExpressionNodeKind.Binary, left, right, 0, 0, default, op));
        }

        private int AddNode(ExpressionNode node) => _nodes.Add(node);

        private void AddArgument(int arg) => _args.Add(arg);

        private bool Match(ReadOnlySpan<byte> token)
        {
            SkipWhiteSpace();
            if (_pos + token.Length > _text.Length)
            {
                return false;
            }

            if (!_text.Slice(_pos, token.Length).SequenceEqual(token))
            {
                return false;
            }

            _pos += token.Length;
            return true;
        }

        public void SkipWhiteSpace()
        {
            while (!End && IsWhiteSpace(Peek()))
            {
                _pos++;
            }
        }

        public void AddError(string message) => AddError(message, _pos);

        private void AddError(string message, int position)
        {
            // The parse stopped for the depth, and the rest has no meaning.
            if (_tooDeep)
            {
                return;
            }

            var location = new TextRange(
                Start: position,
                Length: 0,
                StartLine: 1,
                StartColumn: position + 1,
                EndLine: 1,
                EndColumn: position + 1);
            _diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error, message, location));
        }

        public ExpressionNode[] NodesToArray() => _nodes.ToArray();

        public int[] ArgumentsToArray() => _args.ToArray();

        public Diagnostic[] DiagnosticsToArray() => _diagnostics.ToArray();

        public ReadOnlySpan<ExpressionNode> NodesAsSpan() => _nodes.AsSpan();

        public ReadOnlySpan<int> ArgsAsSpan() => _args.AsSpan();

        public ReadOnlySpan<Diagnostic> DiagnosticsAsSpan() => _diagnostics.AsSpan();

        public void Dispose()
        {
            _nodes.Dispose();
            _args.Dispose();
            _diagnostics.Dispose();
        }

        private byte Peek() => _text[_pos];

        private static bool IsDigit(byte b) => b is >= (byte)'0' and <= (byte)'9';

        private static bool IsLetter(byte b) =>
            (b is >= (byte)'a' and <= (byte)'z') || (b is >= (byte)'A' and <= (byte)'Z');
    }
}
