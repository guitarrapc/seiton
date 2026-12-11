using System.Buffers;
using System.Text;
using Seiton.Core.Generated;
using Seiton.Core.Parsing.Ast;

namespace Seiton.Core.Parsing;

public static partial class WorkflowParser
{
    private static string BuildStepDuplicateKeyHelp(ReadOnlySpan<byte> keyUtf8)
    {
        if (keyUtf8.SequenceEqual("env"u8))
        {
            return "YAML mapping keys must be unique. Merge variables into a single env: block.";
        }

        return $"YAML mapping keys must be unique. Keep only one \"{Encoding.UTF8.GetString(keyUtf8)}\" key in this step.";
    }

    private static void ReportPrimaryConflict(
        ref PooledBuffer<Diagnostic> diagnostics,
        SectionText stepPrefix,
        StepSchema.MappingKey firstPrimaryKey,
        TextPosition firstPrimaryMark,
        StepSchema.FormId incomingForm,
        StepParseContext context)
    {
        var firstKeyName = Encoding.UTF8.GetString(StepSchema.MappingKeyTable.Utf8Key((int)firstPrimaryKey));
        var expectedKeys = StepParseContextRules.GetExpectedKeys(context, incomingForm);
        var desc = StepSchema.GetUnexpectedKeyDescription(incomingForm);
        AddError(
            ref diagnostics,
            $"{stepPrefix} has unexpected key \"{firstKeyName}\" for {desc}. expected one of {expectedKeys}",
            firstPrimaryMark);
    }

    private static void ReportDisallowedStepKey(
        ref PooledBuffer<Diagnostic> diagnostics,
        SectionText stepPrefix,
        string keyName,
        TextPosition keyMark,
        StepSchema.FormId form,
        StepParseContext context)
    {
        if (keyMark == default)
        {
            return;
        }

        var expectedKeys = StepParseContextRules.GetExpectedKeys(context, form);
        var desc = StepSchema.GetUnexpectedKeyDescription(form);
        AddError(
            ref diagnostics,
            $"{stepPrefix} has unexpected key \"{keyName}\" for {desc}. expected one of {expectedKeys}",
            keyMark);
    }

    private static void AddStepUnexpectedKeyError(
        ref PooledBuffer<Diagnostic> diagnostics,
        SectionText stepPrefix,
        string unknownKey,
        Utf8Slice unknownKeySlice,
        TextPosition keyMark,
        StepSchema.FormId form)
    {
        var expectedKeys = StepSchema.GetExpectedKeys(form);
        var desc = StepSchema.GetUnexpectedKeyDescription(form);
        var suggestion = SuggestionHelper.FindClosestFromFormattedKeys(unknownKey, expectedKeys);
        var msg = suggestion is not null
            ? $"{stepPrefix} has unexpected key \"{unknownKey}\" for {desc}. did you mean \"{suggestion}\"? expected one of {expectedKeys}"
            : $"{stepPrefix} has unexpected key \"{unknownKey}\" for {desc}. expected one of {expectedKeys}";
        var fix = suggestion is not null
            ? new DiagnosticFix($"replace '{unknownKey}' with '{suggestion}'", [new TextEdit(unknownKeySlice.Offset, unknownKeySlice.Length, suggestion)])
            : (DiagnosticFix?)null;
        AddError(ref diagnostics, msg, keyMark, fix);
    }

    private const int MaxStepTimeoutMinutes = 360;
    private const int MaxExpressionLength = 21_000;
    private const int FormatExpressionOverhead = 10;

    private static void ReportRunExpressionLength<TReader>(ref TReader reader, ref PooledBuffer<Diagnostic> diagnostics, SectionText stepPrefix, ReadOnlySpan<byte> source, TextPosition mark)
        where TReader : IYamlStreamReader, allows ref struct
    {
        var value = reader.GetScalarUtf8();
        // Even doubling every byte and adding the format wrapper cannot take a short value over the limit.
        if (value.Length <= (MaxExpressionLength - FormatExpressionOverhead) / 2)
        {
            return;
        }

        var open = value.IndexOf("${{"u8);
        if (open < 0)
        {
            return;
        }

        var length = value.IndexOf("\r\n"u8) >= 0
            ? GetRunExpressionLengthWithNormalizedLineBreaks(ref reader, source, value, open)
            : GetRunExpressionLength(value, open);
        if (length > MaxExpressionLength)
        {
            AddError(ref diagnostics, $"{stepPrefix} run expression is {length} UTF-16 code units long. GitHub allows at most {MaxExpressionLength}", mark);
        }
    }

    private static long GetRunExpressionLengthWithNormalizedLineBreaks<TReader>(ref TReader reader, ReadOnlySpan<byte> source, ReadOnlySpan<byte> value, int open)
        where TReader : IYamlStreamReader, allows ref struct
    {
        ReadOnlySpan<byte> quotedSource = default;
        var slice = reader.GetScalarSlice();
        var scalarSource = slice.AsSpan(source);
        // A bare CR can join a separate LF after the tokenizer removes indentation.
        while (scalarSource.IndexOf((byte)'\r') is >= 0 and var cr)
        {
            if (cr + 1 == scalarSource.Length || scalarSource[cr + 1] != (byte)'\n')
            {
                return GetRunExpressionLength(value, open);
            }

            scalarSource = scalarSource[(cr + 2)..];
        }

        if (reader.IsScalarQuoted())
        {
            var quote = slice.Offset - 1;
            if (quote < 0 || source[quote] is not ((byte)'\'' or (byte)'"'))
            {
                return GetRunExpressionLength(value, open);
            }

            if (source[quote] == (byte)'"')
            {
                quotedSource = source[quote..Math.Min(slice.Offset + slice.Length + 1, source.Length)];
                if (quotedSource.IndexOf("\r\n"u8) < 0)
                {
                    return GetRunExpressionLength(value, open);
                }
            }
        }

        var rented = ArrayPool<byte>.Shared.Rent(value.Length);
        try
        {
            var buffer = rented.AsSpan(0, value.Length);
            if (!quotedSource.IsEmpty)
            {
                // Track physical breaks so that a quoted escape still counts both of its decoded bytes.
                buffer.Clear();
                if (!QuotedScalarText.TryMarkPhysicalCrLf(quotedSource, value, buffer))
                {
                    return GetRunExpressionLength(value, open);
                }
            }

            var normalized = buffer[..NormalizeRunLineBreaks(value, buffer, normalizeAll: quotedSource.IsEmpty)];
            return GetRunExpressionLength(normalized, normalized.IndexOf("${{"u8));
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    private static int NormalizeRunLineBreaks(ReadOnlySpan<byte> value, Span<byte> destination, bool normalizeAll)
    {
        var offset = 0;
        var written = 0;
        while (value[offset..].IndexOf("\r\n"u8) is >= 0 and var next)
        {
            var cr = offset + next;
            var end = cr + (normalizeAll || destination[cr] != 0 ? 0 : 1);
            value[offset..end].CopyTo(destination[written..]);
            written += end - offset;
            destination[written++] = (byte)'\n';
            offset = cr + 2;
        }

        value[offset..].CopyTo(destination[written..]);
        return written + value.Length - offset;
    }

    private static long GetRunExpressionLength(ReadOnlySpan<byte> value, int open)
    {
        // Count the generated format expression without building a second copy of the script.
        long length = FormatExpressionOverhead;
        var argumentIndex = 0;
        var offset = 0;
        do
        {
            var body = value[(open + 3)..];
            var close = ExpressionScanHelpers.FindClosingDelimiter(body);
            if (close < 0)
            {
                return 0;
            }

            var bodyLength = Encoding.UTF8.GetCharCount(TrimExpressionWhitespace(body[..close]));
            if (bodyLength == 0)
            {
                return 0;
            }

            var next = open + 3 + close + 2;
            if (open == 0 && next == value.Length)
            {
                return bodyLength;
            }

            length += GetFormatLiteralLength(value[offset..open]);
            // Each argument adds "{n}" to the format string and ", " before its body.
            length += 5L + bodyLength;
            for (var index = argumentIndex; index >= 10; index /= 10)
            {
                length++;
            }

            argumentIndex++;
            offset = next;
            open = value[offset..].IndexOf("${{"u8);
            if (open >= 0)
            {
                open += offset;
            }
        } while (open >= 0);

        return length + GetFormatLiteralLength(value[offset..]);
    }

    private static ReadOnlySpan<byte> TrimExpressionWhitespace(ReadOnlySpan<byte> value)
    {
        while (Rune.DecodeFromUtf8(value, out var first, out var firstLength) == OperationStatus.Done
            && Rune.IsWhiteSpace(first))
        {
            value = value[firstLength..];
        }

        while (Rune.DecodeLastFromUtf8(value, out var last, out var lastLength) == OperationStatus.Done
            && Rune.IsWhiteSpace(last))
        {
            value = value[..^lastLength];
        }

        return value;
    }

    private static long GetFormatLiteralLength(ReadOnlySpan<byte> value)
        => (long)Encoding.UTF8.GetCharCount(value) + value.Count((byte)'\'') + value.Count((byte)'{') + value.Count((byte)'}');

    private static void ReportContextDisallowedKey(
        ref PooledBuffer<Diagnostic> diagnostics,
        SectionText stepPrefix,
        string keyName,
        TextPosition keyMark,
        StepParseContext context)
    {
        if (keyMark == default)
        {
            return;
        }

        var scope = StepParseContextRules.GetScopeDescription(context);
        AddError(
            ref diagnostics,
            $"{stepPrefix} has unexpected key \"{keyName}\" for {scope}. expected one of {StepParseContextRules.GetExpectedKeys(context)}",
            keyMark);
    }

    private static void ReportIfDisallowedOnControlStep(
        ref PooledBuffer<Diagnostic> diagnostics,
        SectionText stepPrefix,
        TextPosition ifKeyMark,
        StepSchema.FormId form)
    {
        if (ifKeyMark == default)
        {
            return;
        }

        var desc = StepSchema.GetUnexpectedKeyDescription(form);
        AddError(
            ref diagnostics,
            $"{stepPrefix} has unexpected key \"if\" for {desc}. \"if\" is not supported on parallel, wait, wait-all, or cancel steps",
            ifKeyMark);
    }

    private static StepIdRange ParseSteps<TReader>(
        ref TReader reader,
        AstArena arena,
        ref PooledBuffer<Diagnostic> diagnostics,
        ReadOnlySpan<byte> source,
        string stepPathPrefix,
        StepParseContext context)
        where TReader : IYamlStreamReader, allows ref struct
    {
        // Steps collect into a scratch buffer first: nested parallel parsing appends step
        // rows non-contiguously, so the list must go through the shared StepId store.
        var steps = new PooledBuffer<StepId>(8);
        try
        {
            reader.Read();

            var stepIndex = 0;
            while (!reader.End && reader.CurrentKind != YamlEventKind.SequenceEnd)
            {
                stepIndex++;
                var anchorsBefore = reader.AnchorAndAliasCountBeforeCurrent;
                var inAnchoredNode = reader.IsInAnchoredNode;
                var step = ParseStep(ref reader, arena, ref diagnostics, source, stepPathPrefix, stepIndex, context);
                if (step.HasValue)
                {
                    if (inAnchoredNode || reader.AnchorAndAliasCountBeforeCurrent != anchorsBefore)
                    {
                        arena.MarkStepWithAnchors(step);
                    }

                    steps.Add(step);
                }
            }

            if (reader.CurrentKind == YamlEventKind.SequenceEnd)
            {
                reader.Read();
            }

            // Always anchored (HasValue true), even when empty or after errors — the steps:
            // key was present, matching the old unconditionally-non-null list semantic.
            return arena.AddStepIdList(steps.AsSpan());
        }
        finally { steps.Dispose(); }
    }

    private static StepId ParseStep<TReader>(
        ref TReader reader,
        AstArena arena,
        ref PooledBuffer<Diagnostic> diagnostics,
        ReadOnlySpan<byte> source,
        string stepPathPrefix,
        int stepIndex,
        StepParseContext context)
        where TReader : IYamlStreamReader, allows ref struct
    {
        // Lazily formatted: the "{prefix}[{index}]" string is only materialized when a
        // diagnostic is actually emitted (SectionText.ToString at the AddError sites).
        var stepPrefix = new SectionText(stepPathPrefix, stepIndex);
        var missingPrimaryMessage = StepParseContextRules.GetMissingPrimaryMessage(context);

        if (reader.CurrentKind != YamlEventKind.MappingStart)
        {
            if (reader.CurrentKind == YamlEventKind.Scalar
                && (reader.GetScalarTag() == ScalarTag.Null || reader.GetScalarUtf8().Length == 0))
            {
                AddError(ref diagnostics, $"{stepPrefix} element of \"steps\" section should not be empty. please remove this section if it's unnecessary", reader.CurrentStart);
                AddError(ref diagnostics, $"{stepPrefix} {missingPrimaryMessage}", reader.CurrentStart);
            }
            else if (reader.CurrentKind == YamlEventKind.Alias)
            {
                AddError(ref diagnostics, $"{stepPrefix} element of \"steps\" section is alias node but mapping node is expected", reader.CurrentStart);
                AddError(ref diagnostics, $"{stepPrefix} {missingPrimaryMessage}", reader.CurrentStart);
            }
            else
            {
                AddError(ref diagnostics, $"{stepPrefix} must be object", reader.CurrentStart);
                AddError(ref diagnostics, $"{stepPrefix} {missingPrimaryMessage}", reader.CurrentStart);
            }
            reader.SkipCurrentNode();
            return default;
        }

        var stepMark = reader.CurrentStart;
        StepSchema.FormId? stepForm = null;
        StepSchema.MappingKey firstPrimaryKey = default;
        TextPosition firstPrimaryMark = default;
        TextPosition shellKeyMark = default;
        TextPosition wdKeyMark = default;
        TextPosition withKeyMark = default;
        TextPosition backgroundKeyMark = default;
        string? deferredUnknownKey = null;
        TextPosition deferredUnknownMark = default;
        Utf8Slice deferredUnknownKeySlice = default;
        var hasAnyKey = false;
        var hasPrimary = false;
        StringNodeId idNode = default;
        StringNodeId ifNode = default;
        TextPosition ifKeyMark = default;
        StringNodeId nameNode = default;
        BoolNodeId backgroundNode = default;
        EnvId envNode = default;
        BoolNodeId continueOnErrorNode = default;
        FloatNodeId timeoutMinutesNode = default;
        StringNodeId runNode = default;
        StringNodeId usesNode = default;
        TextRange? usesKeyRange = null;
        StringNodeId shellNode = default;
        StringNodeId workingDirectoryNode = default;
        NodeRange withInputs = default;
        StringNodeId dockerEntrypoint = default;
        StringNodeId dockerArgs = default;
        StringIdRange waitTargets = default;
        StringNodeId cancelTarget = default;
        StepIdRange parallelSteps = default;
        TextPosition parallelKeyMark = default;
        TextPosition firstKeyStart = default;
        ulong seen = 0;
        Span<long> stepKeyFirstMark = stackalloc long[StepSchema.MappingKeyTable.KeyCount];

        reader.Read();
        while (!reader.End && reader.CurrentKind != YamlEventKind.MappingEnd)
        {
            hasAnyKey = true;
            if (reader.CurrentKind != YamlEventKind.Scalar)
            {
                AddError(ref diagnostics, $"{stepPrefix} key must be string", reader.CurrentStart);
                reader.SkipCurrentNode();
                if (!reader.End && reader.CurrentKind != YamlEventKind.MappingEnd)
                {
                    reader.SkipCurrentNode();
                }
                continue;
            }

            var keyMark = reader.CurrentStart;

            // The source position: a key read through an alias has the position of its anchor, which can be outside the step.
            if (firstKeyStart.Line == 0)
            {
                firstKeyStart = reader.CurrentSourceStart;
            }

            var keyUtf8 = reader.GetScalarUtf8();
            if (IsMergeKey(keyUtf8, keyMark, ref diagnostics, stepPrefix))
            {
                reader.Read();
                if (!reader.End && reader.CurrentKind != YamlEventKind.MappingEnd)
                {
                    reader.SkipCurrentNode();
                }

                continue;
            }

            if (Utf8MappingDispatch.TryMatchFirstOrdered<StepSchema.MappingKeyTable>(keyUtf8, out var stepKeyOrd))
            {
                var keyLen = keyUtf8.Length;
                reader.Read();
                if (!TrySetBit(ref seen, stepKeyOrd))
                {
                    var dupName = StepSchema.MappingKeyTable.Utf8Key(stepKeyOrd);
                    var dupKeyName = Encoding.UTF8.GetString(dupName);
                    var prevMark = stepKeyFirstMark[stepKeyOrd];
                    var prevLine = (int)(prevMark >> 32);
                    var prevCol = (int)(prevMark & 0xFFFFFFFF);
                    AddError(
                        ref diagnostics,
                        $"{stepPrefix} key \"{dupKeyName}\" is duplicated in step. previously defined at line:{prevLine},col:{prevCol}",
                        keyMark,
                        BuildStepDuplicateKeyHelp(dupName));
                    if (!reader.End && reader.CurrentKind != YamlEventKind.MappingEnd)
                    {
                        reader.SkipCurrentNode();
                    }

                    continue;
                }

                if (stepKeyOrd < stepKeyFirstMark.Length)
                {
                    stepKeyFirstMark[stepKeyOrd] = ((long)keyMark.Line << 32) | (uint)keyMark.Col;
                }

                var stepKey = (StepSchema.MappingKey)stepKeyOrd;
                var isPrimaryKey = StepSchema.IsPrimaryMappingKey(stepKey);
                if (isPrimaryKey)
                {
                    var newForm = StepSchema.PrimaryFormForMappingKey(stepKey);
                    if (!StepParseContextRules.IsPrimaryFormAllowed(context, newForm))
                    {
                        ReportContextDisallowedKey(
                            ref diagnostics,
                            stepPrefix,
                            Encoding.UTF8.GetString(StepSchema.MappingKeyTable.Utf8Key(stepKeyOrd)),
                            keyMark,
                            context);
                        if (!reader.End && reader.CurrentKind != YamlEventKind.MappingEnd)
                        {
                            reader.SkipCurrentNode();
                        }

                        continue;
                    }

                    if (stepForm is StepSchema.FormId existingForm && existingForm != newForm)
                    {
                        ReportPrimaryConflict(ref diagnostics, stepPrefix, firstPrimaryKey, firstPrimaryMark, newForm, context);
                    }

                    firstPrimaryKey = stepKey;
                    firstPrimaryMark = keyMark;
                    stepForm = newForm;
                    hasPrimary = true;
                }

                switch (stepKey)
                {
                    case StepSchema.MappingKey.Background:
                        backgroundKeyMark = keyMark;
                        if (!reader.End)
                        {
                            backgroundNode = ParseBool(ref reader, arena, out var bgErr, out var bgMark);
                            if (bgErr) AddError(ref diagnostics, $"{stepPrefix} background must be bool", bgMark);
                        }

                        break;

                    case StepSchema.MappingKey.Run:
                        if (!reader.End)
                        {
                            if (reader.CurrentKind == YamlEventKind.Scalar)
                            {
                                ReportRunExpressionLength(ref reader, ref diagnostics, stepPrefix, source, keyMark);
                            }

                            runNode = ParseStringAndValidateExpression(
                                ref reader, arena, ref diagnostics,
                                ExpressionValidationContext.StepRun,
                                out var runErr,
                                out var runMark,
                                parseWholeValueIfNoEmbedded: false);
                            if (runErr) AddError(ref diagnostics, $"{stepPrefix} run must be string", runMark);
                        }

                        break;

                    case StepSchema.MappingKey.Uses:
                        usesKeyRange = BuildScalarLocation(keyMark, keyLen);
                        if (!reader.End)
                        {
                            usesNode = ParseString(ref reader, arena, out var usesErr, out var usesMark);
                            if (usesErr) AddError(ref diagnostics, $"{stepPrefix} uses must be string", usesMark);
                        }

                        break;

                    case StepSchema.MappingKey.Wait:
                        if (!reader.End && reader.CurrentKind != YamlEventKind.MappingEnd)
                        {
                            waitTargets = ParseStringOrStringSequence(
                                ref reader, arena, ref diagnostics,
                                out var waitErr,
                                out var waitMark,
                                allowEmpty: false,
                                allowElemEmpty: false);
                            if (waitErr)
                            {
                                AddError(ref diagnostics, $"{stepPrefix} wait must be string or non-empty sequence of strings", waitMark);
                            }
                            else if (waitTargets.Count == 0)
                            {
                                AddError(ref diagnostics, $"{stepPrefix} wait must be string or non-empty sequence of strings", keyMark);
                            }
                        }
                        else if (!reader.End)
                        {
                            AddError(ref diagnostics, $"{stepPrefix} wait must be string or non-empty sequence of strings", keyMark);
                        }

                        break;

                    case StepSchema.MappingKey.WaitAll:
                        if (!reader.End && reader.CurrentKind != YamlEventKind.MappingEnd)
                        {
                            if (!TryParseNullaryStepValue(ref reader, out var waErr, out var waMark))
                            {
                                AddError(ref diagnostics, $"{stepPrefix} wait-all must be null, empty, or true", waMark);
                            }
                        }

                        break;

                    case StepSchema.MappingKey.Cancel:
                        if (!reader.End)
                        {
                            cancelTarget = ParseString(ref reader, arena, out var cancelErr, out var cancelMark, allowEmpty: false);
                            if (cancelErr)
                            {
                                var cancelMsg = cancelTarget.HasValue
                                    ? $"{stepPrefix} cancel target should not be empty"
                                    : $"{stepPrefix} cancel must be string";
                                AddError(ref diagnostics, cancelMsg, cancelMark);
                            }
                        }

                        break;

                    case StepSchema.MappingKey.Parallel:
                        parallelKeyMark = keyMark;
                        if (reader.CurrentKind != YamlEventKind.SequenceStart)
                        {
                            AddError(ref diagnostics, $"{stepPrefix} parallel must be non-empty sequence of steps", reader.CurrentStart);
                            if (!reader.End && reader.CurrentKind != YamlEventKind.MappingEnd)
                            {
                                reader.SkipCurrentNode();
                            }
                        }
                        else
                        {
                            parallelSteps = ParseSteps(ref reader, arena, ref diagnostics, source, $"{stepPrefix}.parallel", StepParseContext.ParallelChild);
                            if (parallelSteps.Count == 0)
                            {
                                AddError(ref diagnostics, $"{stepPrefix} parallel must be non-empty sequence of steps", parallelKeyMark);
                            }
                        }

                        break;

                    case StepSchema.MappingKey.Name:
                        if (!reader.End)
                        {
                            nameNode = ParseString(ref reader, arena, out var nameErr, out var nameMark);
                            if (nameErr) AddError(ref diagnostics, $"{stepPrefix} name must be string", nameMark);
                        }

                        break;

                    case StepSchema.MappingKey.Id:
                        if (!reader.End)
                        {
                            idNode = ParseString(ref reader, arena, out var idErr, out var idMark);
                            if (idErr)
                            {
                                var idMsg = idNode.HasValue
                                    ? $"{stepPrefix} step id should not be empty"
                                    : $"{stepPrefix} id must be string";
                                AddError(ref diagnostics, idMsg, idMark);
                            }
                        }

                        break;

                    case StepSchema.MappingKey.If:
                        ifKeyMark = keyMark;
                        if (stepForm is StepSchema.FormId existingIfForm
                            && !StepParseContextRules.IsIfKeyAllowed(existingIfForm))
                        {
                            ReportIfDisallowedOnControlStep(ref diagnostics, stepPrefix, keyMark, existingIfForm);
                            ifKeyMark = default;
                            if (!reader.End && reader.CurrentKind != YamlEventKind.MappingEnd)
                            {
                                reader.SkipCurrentNode();
                            }

                            break;
                        }

                        if (!reader.End)
                        {
                            ifNode = ParseExpression(
                                ref reader, arena, ref diagnostics,
                                ExpressionValidationContext.StepIf,
                                out var ifErr,
                                out var ifMark);
                            if (ifErr) AddError(ref diagnostics, $"{stepPrefix} if must be string", ifMark);
                        }

                        break;

                    case StepSchema.MappingKey.With:
                        withKeyMark = keyMark;
                        if (!reader.End)
                        {
                            withInputs = ParseStepWithInputsNode(
                                ref reader, arena, ref diagnostics,
                                source,
                                stepPrefix,
                                out var entrypoint,
                                out var args);
                            dockerEntrypoint = entrypoint;
                            dockerArgs = args;
                        }

                        break;

                    case StepSchema.MappingKey.Shell:
                        shellKeyMark = keyMark;
                        if (!reader.End)
                        {
                            shellNode = ParseString(ref reader, arena, out var shellErr, out var shellMark);
                            if (shellErr) AddError(ref diagnostics, $"{stepPrefix} shell must be string", shellMark);
                        }

                        break;

                    case StepSchema.MappingKey.WorkingDirectory:
                        wdKeyMark = keyMark;
                        if (!reader.End)
                        {
                            workingDirectoryNode = ParseStringAndValidateExpression(
                                ref reader, arena, ref diagnostics,
                                ExpressionValidationContext.StepWorkingDirectory,
                                out var wdErr,
                                out var wdMark,
                                parseWholeValueIfNoEmbedded: false);
                            if (wdErr) AddError(ref diagnostics, $"{stepPrefix} working-directory must be string", wdMark);
                        }

                        break;

                    case StepSchema.MappingKey.TimeoutMinutes:
                        if (!StepParseContextRules.IsTimeoutMinutesAllowed(context))
                        {
                            ReportContextDisallowedKey(ref diagnostics, stepPrefix, "timeout-minutes", keyMark, context);
                            if (!reader.End && reader.CurrentKind != YamlEventKind.MappingEnd)
                            {
                                reader.SkipCurrentNode();
                            }

                            break;
                        }

                        if (!reader.End)
                        {
                            timeoutMinutesNode = ParseFloatOrExpression(ref reader, arena, ref diagnostics, ExpressionValidationContext.StepTimeoutMinutes, out var tmErr, out var tmMark);
                            if (tmErr) AddError(ref diagnostics, $"{stepPrefix} timeout-minutes must be number or expression", tmMark);
                            if (timeoutMinutesNode.HasValue && !arena.GetFloatExpression(timeoutMinutesNode).HasValue)
                            {
                                var minutes = arena.GetFloatValue(timeoutMinutesNode);
                                if (minutes <= 0)
                                {
                                    AddError(ref diagnostics, $"{stepPrefix} timeout-minutes must be greater than 0", keyMark);
                                }
                                else
                                {
                                    // GitHub runs these values without an error (verified 2026-12-07): 1.5 timed out after 1 minute.
                                    if (minutes != Math.Floor(minutes))
                                    {
                                        AddWarning(ref diagnostics, $"{stepPrefix} timeout-minutes must be an integer. GitHub drops the fraction", keyMark);
                                    }

                                    if (minutes > MaxStepTimeoutMinutes)
                                    {
                                        AddWarning(ref diagnostics, $"{stepPrefix} timeout-minutes must be {MaxStepTimeoutMinutes} or less", keyMark);
                                    }
                                }
                            }
                        }

                        break;

                    case StepSchema.MappingKey.ContinueOnError:
                        if (!reader.End)
                        {
                            continueOnErrorNode = ParseBoolOrExpression(ref reader, arena, ref diagnostics, ExpressionValidationContext.StepContinueOnError, out var coeErr, out var coeMark);
                            if (coeErr) AddError(ref diagnostics, $"{stepPrefix} continue-on-error must be bool or expression", coeMark);
                        }

                        break;

                    case StepSchema.MappingKey.Env:
                        if (!reader.End)
                        {
                            envNode = ParseEnvNode(
                                ref reader, arena, ref diagnostics,
                                source,
                                new SectionText(stepPathPrefix, stepIndex, " env must be object"),
                                ExpressionValidationContext.StepEnv,
                                new SectionText(stepPathPrefix, stepIndex, " env"));
                        }

                        break;
                }

                continue;
            }

            var isKnownButNotHandled = StepSchema.IsKnownMappingKey(keyUtf8);
            string? unknownKey = null;
            Utf8Slice unknownKeySlice = default;
            string? restrictedKnownKeyName = null;
            if (isKnownButNotHandled && StepParseContextRules.IsRestricted(context))
            {
                restrictedKnownKeyName = Encoding.UTF8.GetString(keyUtf8);
            }
            else if (!isKnownButNotHandled)
            {
                unknownKey = Encoding.UTF8.GetString(keyUtf8);
                unknownKeySlice = reader.GetScalarSlice();
            }

            reader.Read();

            if (isKnownButNotHandled)
            {
                if (StepParseContextRules.IsRestricted(context))
                {
                    ReportContextDisallowedKey(
                        ref diagnostics,
                        stepPrefix,
                        restrictedKnownKeyName!,
                        keyMark,
                        context);
                }

                if (!reader.End && reader.CurrentKind != YamlEventKind.MappingEnd)
                {
                    reader.SkipCurrentNode();
                }

                continue;
            }

            if (StepParseContextRules.IsRestricted(context))
            {
                ReportContextDisallowedKey(ref diagnostics, stepPrefix, unknownKey!, keyMark, context);
                if (!reader.End && reader.CurrentKind != YamlEventKind.MappingEnd)
                {
                    reader.SkipCurrentNode();
                }

                continue;
            }

            if (stepForm is StepSchema.FormId form)
            {
                AddStepUnexpectedKeyError(ref diagnostics, stepPrefix, unknownKey!, unknownKeySlice, keyMark, form);
            }
            else if (deferredUnknownKey is null)
            {
                deferredUnknownKey = unknownKey;
                deferredUnknownMark = keyMark;
                deferredUnknownKeySlice = unknownKeySlice;
            }

            if (!reader.End && reader.CurrentKind != YamlEventKind.MappingEnd)
            {
                reader.SkipCurrentNode();
            }
        }

        if (reader.CurrentKind == YamlEventKind.MappingEnd)
        {
            reader.Read();
        }

        if (deferredUnknownKey is not null && stepForm is StepSchema.FormId deferredForm)
        {
            AddStepUnexpectedKeyError(ref diagnostics, stepPrefix, deferredUnknownKey, deferredUnknownKeySlice, deferredUnknownMark, deferredForm);
        }

        var emptyMark = stepMark;
        if (!hasAnyKey && stepMark.Offset > 0 && stepMark.Offset <= source.Length)
        {
            for (var i = stepMark.Offset - 1; i >= 0 && i > stepMark.Offset - 80; i--)
            {
                if (source[i] == (byte)'{')
                {
                    emptyMark = reader.ComputePositionFromOffset(i);
                    break;
                }
            }
        }

        if (!hasAnyKey)
        {
            AddError(ref diagnostics, $"{stepPrefix} element of \"steps\" section should not be empty. please remove this section if it's unnecessary", emptyMark);
        }

        if (!hasPrimary)
        {
            AddError(ref diagnostics, $"{stepPrefix} {missingPrimaryMessage}", hasAnyKey ? stepMark : emptyMark);
        }

        if (stepForm is StepSchema.FormId resolvedForm)
        {
            switch (resolvedForm)
            {
                case StepSchema.FormId.Run:
                    ReportDisallowedStepKey(ref diagnostics, stepPrefix, "with", withKeyMark, resolvedForm, context);
                    break;
                case StepSchema.FormId.Uses:
                    ReportDisallowedStepKey(ref diagnostics, stepPrefix, "shell", shellKeyMark, resolvedForm, context);
                    ReportDisallowedStepKey(ref diagnostics, stepPrefix, "working-directory", wdKeyMark, resolvedForm, context);
                    break;
                default:
                    ReportDisallowedStepKey(ref diagnostics, stepPrefix, "shell", shellKeyMark, resolvedForm, context);
                    ReportDisallowedStepKey(ref diagnostics, stepPrefix, "working-directory", wdKeyMark, resolvedForm, context);
                    ReportDisallowedStepKey(ref diagnostics, stepPrefix, "with", withKeyMark, resolvedForm, context);
                    ReportDisallowedStepKey(ref diagnostics, stepPrefix, "background", backgroundKeyMark, resolvedForm, context);
                    break;
            }

            if (StepParseContextRules.IsRestricted(context)
                && backgroundKeyMark != default
                && !StepParseContextRules.IsBackgroundModifierAllowed(context, resolvedForm))
            {
                ReportContextDisallowedKey(
                    ref diagnostics,
                    stepPrefix,
                    "background",
                    backgroundKeyMark,
                    context);
            }

            if (ifKeyMark != default && !StepParseContextRules.IsIfKeyAllowed(resolvedForm))
            {
                ReportIfDisallowedOnControlStep(ref diagnostics, stepPrefix, ifKeyMark, resolvedForm);
                ifNode = default;
                ifKeyMark = default;
            }
        }

        StepExecKind execKind;
        int execPayload;
        TextRange execRange = default;
        switch (stepForm)
        {
            case StepSchema.FormId.Run:
                {
                    execRange = runNode.HasValue ? arena.GetStringRange(runNode) : default;
                    execPayload = arena.AddExecRun(new ExecRunData
                    {
                        Run = runNode.HasValue ? runNode : arena.AddString(default, false, default),
                        Shell = shellNode,
                        WorkingDirectory = workingDirectoryNode,
                        Range = execRange,
                    });
                    execKind = StepExecKind.Run;
                    break;
                }
            case StepSchema.FormId.Uses:
                {
                    execRange = usesNode.HasValue ? arena.GetStringRange(usesNode) : default;
                    execPayload = arena.AddExecAction(new ExecActionData
                    {
                        Uses = usesNode.HasValue ? usesNode : arena.AddString(default, false, default),
                        UsesKeyRange = usesKeyRange,
                        Inputs = withInputs,
                        Entrypoint = dockerEntrypoint,
                        Args = dockerArgs,
                        Range = execRange,
                    });
                    execKind = StepExecKind.Action;
                    break;
                }
            case StepSchema.FormId.Wait:
                {
                    execRange = waitTargets.Count > 0 ? arena.GetStringRange(arena.GetStringIdAt(waitTargets, 0)) : default;
                    execPayload = arena.AddExecWait(new ExecWaitData
                    {
                        Targets = waitTargets,
                        Range = execRange,
                    });
                    execKind = StepExecKind.Wait;
                    break;
                }
            case StepSchema.FormId.WaitAll:
                {
                    execRange = firstPrimaryMark != default ? BuildScalarLocation(firstPrimaryMark, 8) : default;
                    execPayload = arena.AddExecWaitAll(new ExecWaitAllData
                    {
                        Range = execRange,
                    });
                    execKind = StepExecKind.WaitAll;
                    break;
                }
            case StepSchema.FormId.Cancel:
                {
                    execRange = cancelTarget.HasValue ? arena.GetStringRange(cancelTarget) : default;
                    execPayload = arena.AddExecCancel(new ExecCancelData
                    {
                        Target = cancelTarget.HasValue ? cancelTarget : arena.AddString(default, false, default),
                        Range = execRange,
                    });
                    execKind = StepExecKind.Cancel;
                    break;
                }
            case StepSchema.FormId.Parallel:
                {
                    execRange = parallelKeyMark != default ? BuildScalarLocation(parallelKeyMark, 8) : default;
                    execPayload = arena.AddExecParallel(new ExecParallelData
                    {
                        Steps = parallelSteps,
                        Range = execRange,
                    });
                    execKind = StepExecKind.Parallel;
                    break;
                }
            default:
                {
                    execPayload = arena.AddExecRun(new ExecRunData());
                    execKind = StepExecKind.Run;
                    break;
                }
        }

        return arena.AddStep(new StepData
        {
            Id = idNode,
            If = ifNode,
            IfKeyRange = ifNode.HasValue ? BuildScalarLocation(ifKeyMark, 2) : null,
            Name = nameNode,
            Background = stepForm is StepSchema.FormId bgForm
                && StepParseContextRules.IsBackgroundModifierAllowed(context, bgForm)
                && backgroundNode.HasValue
                ? backgroundNode
                : default,
            ExecKind = execKind,
            ExecPayload = execPayload,
            Env = envNode,
            ContinueOnError = continueOnErrorNode,
            TimeoutMinutes = timeoutMinutesNode,
            Range = execRange,
            FirstKeyStart = firstKeyStart,
        });
    }

    private static bool TryParseNullaryStepValue<TReader>(ref TReader reader, out bool needsError, out TextPosition errorMark)
        where TReader : IYamlStreamReader, allows ref struct
    {
        needsError = false;
        errorMark = default;

        if (reader.End)
        {
            return true;
        }

        if (reader.CurrentKind == YamlEventKind.MappingEnd)
        {
            return true;
        }

        if (reader.CurrentKind != YamlEventKind.Scalar)
        {
            needsError = true;
            errorMark = reader.CurrentStart;
            reader.SkipCurrentNode();
            return false;
        }

        var valueUtf8 = reader.GetScalarUtf8();
        var tag = reader.GetScalarTag();
        if (tag == ScalarTag.Null || valueUtf8.Length == 0)
        {
            reader.Read();
            return true;
        }

        if (TryParseBool(valueUtf8, tag, out var value) && value)
        {
            reader.Read();
            return true;
        }

        needsError = true;
        errorMark = reader.CurrentStart;
        reader.Read();
        return false;
    }

    private static NodeRange ParseStepWithInputsNode<TReader>(
        ref TReader reader,
        AstArena arena,
        ref PooledBuffer<Diagnostic> diagnostics,
        ReadOnlySpan<byte> source,
        SectionText stepPrefix,
        out StringNodeId entrypoint,
        out StringNodeId args)
        where TReader : IYamlStreamReader, allows ref struct
    {
        entrypoint = default;
        args = default;

        if (reader.CurrentKind != YamlEventKind.MappingStart)
        {
            AddError(ref diagnostics, "\"with\" section is scalar node but mapping node is expected", reader.CurrentStart);
            reader.SkipCurrentNode();
            return default;
        }

        // Input values touch only scalar tables, so rows of this with: block append
        // contiguously and the range can anchor directly on the action-input table.
        var first = arena.ActionInputCount;
        var count = 0;
        var keySet = new DynamicKeySet(stackalloc long[64]);
        reader.Read();
        while (!reader.End && reader.CurrentKind != YamlEventKind.MappingEnd)
        {
            if (reader.CurrentKind != YamlEventKind.Scalar)
            {
                AddError(ref diagnostics, $"{stepPrefix} with must be object", reader.CurrentStart);
                reader.SkipCurrentNode();
                if (!reader.End && reader.CurrentKind != YamlEventKind.MappingEnd)
                {
                    reader.SkipCurrentNode();
                }
                continue;
            }

            var keyMark = reader.CurrentStart;
            var keySlice = reader.GetScalarSlice();
            var keyUtf8 = reader.GetScalarUtf8();
            var isEntrypoint = keyUtf8.SequenceEqual("entrypoint"u8);
            var isArgs = keyUtf8.SequenceEqual("args"u8);

            if (!TryRegisterDynamicKey(
                source,
                keyUtf8,
                keySlice.Offset,
                keySlice.Length,
                keyMark,
                ref diagnostics,
                ref keySet,
                "with"))
            {
                reader.Read();
                if (!reader.End && reader.CurrentKind != YamlEventKind.MappingEnd)
                {
                    reader.SkipCurrentNode();
                }

                continue;
            }

            reader.Read();
            if (reader.End)
            {
                break;
            }

            var value = ParseStringAndValidateExpression(
                ref reader, arena, ref diagnostics,
                ExpressionValidationContext.StepWith,
                out var withErr,
                out var withMark,
                parseWholeValueIfNoEmbedded: false);
            if (withErr) AddError(ref diagnostics, $"{stepPrefix} with.{DecodeUtf8(source, keySlice)} must be string", withMark);

            if (!value.HasValue)
            {
                continue;
            }

            arena.AddActionInput(new ActionInputData { Key = keySlice, Value = value });
            count++;
            if (isEntrypoint)
            {
                entrypoint = value;
            }
            else if (isArgs)
            {
                args = value;
            }
        }

        if (reader.CurrentKind == YamlEventKind.MappingEnd)
        {
            reader.Read();
        }

        return new NodeRange(first, count);
    }
}
