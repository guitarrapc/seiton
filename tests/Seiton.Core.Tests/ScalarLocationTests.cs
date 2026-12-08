using System.Text;
using Seiton.Core.Linting;
using Seiton.Core.Linting.Rules;
using Seiton.Core.Parsing;

namespace Seiton.Core.Tests;

// A decoded scalar may join lines or remove indentation, so these tests compare slices against the source bytes.
public sealed class ScalarLocationTests
{
    // A run of 17 blanks in a plain scalar, or of 33 in a quoted scalar, is the shortest that the YAML parser decodes to NUL
    // bytes and blanks.
    private const string Blanks17 = "                 ";
    private const string Blanks33 = Blanks17 + "                ";
    private const string Tabs17 = "\t\t\t\t\t\t\t\t\t\t\t\t\t\t\t\t\t";

    // A run of NUL bytes in the text, as long as the shortest run that can stand for blanks, and its escapes in a
    // double-quoted scalar.
    private const string Nul16 = "\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0";
    private const string EscapedNul16 = "\\0\\0\\0\\0\\0\\0\\0\\0\\0\\0\\0\\0\\0\\0\\0\\0";

    // « and » mark the text that the slice of one scalar has to cover. They are removed before the text is read.
    [Test]
    // Plain
    [Arguments("a: «x»\nb: z\n")]
    [Arguments("a: «x\n  y»\nb: z\n")]
    [Arguments("- a: «x\n    y»\n  b: z\n")]
    [Arguments("a:\n  «x\n  y»\nb: z\n")]
    [Arguments("a:\n  «x\n      y\n   w»\nb: z\n")]
    [Arguments("a: «x\n\n  y»\nb: z\n")]
    [Arguments("a: «x\n\n\n  y\n   \n  w»\nb: z\n")]
    [Arguments("a: «x  \t\n  y» \nb: z\n")]
    [Arguments("a: «x\r\n  y»\r\nb: z\r\n")]
    [Arguments("a: «x\r\n\r\n\r\n  y»\r\nb: z\r\n")]
    [Arguments("a: «x\r  y»\nb: z\n")]
    [Arguments("a: # x\r  «x\n  y»\n")]
    [Arguments("a: «x\n  y»")]
    [Arguments("a: «x\n  y»\n...\n")]
    [Arguments("---\na: «x\n  y»\n---\nb: z\n")]
    [Arguments("%YAML 1.2\n---\na: «x\n  y»\n")]
    [Arguments("\uFEFFa: «x\n  y»\n")]
    [Arguments("a: # x y\n  «x\n  y» # x y\n# x y\nb: z\n")]
    [Arguments("a: &x «x\n  y»\nb: *x\n")]
    [Arguments("a: !!str «x\n  y»\nb: z\n")]
    [Arguments("a: &q !!str\n  «x\n  y»\nb: z\n")]
    [Arguments("{a: «x\n  y», b: z}\n")]
    [Arguments("{\"a\":«x\n  y», b: z}\n")]
    [Arguments("[«x\n  y», z]\n")]
    [Arguments("{a: «x\n  y» # c\n  , b: z}\n")]
    [Arguments("- - «x\n    y»\n  - z\n")]
    [Arguments("? x\n: «w\n  v»\n")]
    [Arguments("a: «-x\n  - y\n  ?z :w»\nb: z\n")]
    [Arguments("a: «x#y\n  y#z»\nb: z\n")]
    [Arguments("a: «x 'q'\n  \"y\" 'z''»\nb: z\n")]
    [Arguments("a: «x \\\n  y»\nb: z\n")]
    [Arguments("a: «x   w\n  y   v»\nb: z\n")]
    [Arguments("x: «x x\n  x»\nb: z\n")]
    [Arguments("a: «あ\n  い»\nb: z\n")]
    [Arguments("a: null\nb: «x\n  y»\nc: ~\nd: z\n")]
    [Arguments("a: ''\nb: «x\n  y»\n")]
    [Arguments("null: «x\n  y»\n")]
    [Arguments("a: |\n\n\nb: «x\n  y»\n")]
    [Arguments("a: >-\nb: «x\n  y»\n")]
    [Arguments("a: *x\nb: «x\n  y»\n", true)]
    // Behind an empty quoted scalar that a comment follows directly. The text of the comment spells the value.
    [Arguments("- ''#a\n- «a»\n")]
    [Arguments("a: \"\"#b\n«b»: x\n")]
    [Arguments("- ''#x y\n- \"«x y»\"\n")]
    // Behind an empty double-quoted scalar spelled with an escaped line break. The comment behind it spells the value.
    [Arguments("- \"\\\n  \"#a\n- «a»\n")]
    [Arguments("a: \"\\\n  \" # b\n«b»: x\n")]
    [Arguments("- \"\\\r\n\" # x y\n- \"«x y»\"\n")]
    // Behind an anchor that a ':' or '?' follows directly. The YAML parser ends the name of the anchor there, and the
    // value starts there. The text in front of the anchor spells the value.
    [Arguments("- #:x\n  &a«:x»\n")]
    [Arguments("- #?x\n  &a«?x»\n")]
    [Arguments("- !t:x &a«:x»\n")]
    // Behind an anchor with a digit, a capital letter, '-', '_' or a control byte in its name, which the YAML parser takes
    // into the name. The comment in front of the anchor, or the end of the name, spells the value.
    [Arguments("- #x\n  &a-b_c «x»\n")]
    [Arguments("- #x\n  &a\u0010b «x»\n")]
    [Arguments("- #x\n  &A1-b_c\u0010\u0019 «x»\n")]
    [Arguments("a: &t30 «30»\n")]
    // Plain, behind what is not a scalar, a null or an empty scalar
    [Arguments("\uFEFF- «x\n  y»\n")]
    [Arguments("%YAML 1.2\n--- \n- «x\n  y»\n")]
    [Arguments("﻿%TAG !e! tag:a.com,2000:\n---\n«a»: b\n")]
    [Arguments("﻿--- # about\n«about»: x\n")]
    [Arguments("---\n- «x\n  y»\n")]
    [Arguments("- z\n...\n---\n- «x\n  y»\n")]
    [Arguments("- &x v\n- *x\n- «x\n  y»\n")]
    [Arguments("- ''\n- \"\"\n- «x\n  y»\n")]
    [Arguments("- null\n- ~\n- Null\n- NULL\n-\n- «x\n  y»\n")]
    [Arguments("- |\n- >-\n- «x\n  y»\n")]
    [Arguments("a: >\n«b»: x\n")]
    [Arguments("a:\n  - \t\n«b»: x\n")]
    [Arguments("a: null\n«n»: z\n")]
    [Arguments("- null\n- «null\n  - nul»\n")]
    [Arguments("- «~\n  - \"~ -\"»\n")]
    [Arguments("- ~\n- «~ -»\n")]
    [Arguments("[null , «nullable» , z]\n")]
    [Arguments("[~ , «~/x»]\n")]
    [Arguments("[null  , «null\n  x»]\n")]
    [Arguments("a: !<x,b> «b»\n")]
    [Arguments("a: !<x[b]> «b»\n")]
    [Arguments("!<k,a> «a»: b\n")]
    // Plain, with a long run of blanks
    [Arguments("a: «x" + Blanks17 + "y»\nb: z\n")]
    [Arguments("a: «x" + Tabs17 + "y»\nb: z\n")]
    [Arguments("a: «x\n  y" + Blanks17 + "w»\nb: z\n")]
    [Arguments("a: «x" + Blanks33 + "       y»\nb: z\n")]
    [Arguments("a: «x" + Blanks17 + "y" + Blanks33 + "       w»\nb: z\n")]
    // Plain, with a NUL byte where the lines compared as one text have the blank at the end of the first line
    [Arguments("a: «x  \n  \0»\nb: z\n")]
    // Plain, and the same text elsewhere
    [Arguments("a: «x\n  y»\nb: x y\n")]
    [Arguments("b: x y\na: «x\n  y»\nc: z\n")]
    [Arguments("a: «x\n  y»\nb: x\n  y\n")]
    [Arguments("b: x\n  y\na: «x\n  y»\n")]
    [Arguments("a: «x\n  y»\nx y: z\n")]
    // Quoted
    [Arguments("a: \"«x\n  y»\"\nb: x y\n")]
    [Arguments("b: x y\na: \"«x\n  y»\"\nc: z\n")]
    [Arguments("a: '«x\n  y»'\nb: x y\n")]
    [Arguments("a: '«x\n  y»'\nb: 'x y'\n")]
    [Arguments("a: '«x\n\n  y»'\nb: |-\n  x\n  y\n")]
    [Arguments("a: '«x\r\n\r\n  y»'\r\nb: z\r\n")]
    [Arguments("a: \"«x\r\n\r\n\r\n  y»\"\r\nb: z\r\n")]
    [Arguments("a: \"«x\\\r\n\r\n  y»\"\r\nb: z\r\n")]
    [Arguments("a: '«x\r  y»'\nb: z\n")]
    [Arguments("a: '«x''\n  y»'\nb: z\n")]
    [Arguments("a: \"«x\n\n  \\ny»\"\nb: z\n")]
    [Arguments("{\"a\":\"«x\n y»\", b: z}\n")]
    [Arguments("a: \"«x" + Blanks33 + "y»\"\nb: z\n")]
    [Arguments("a: \"«x\\t" + Blanks33 + "y»\"\nb: z\n")]
    [Arguments("a: '«x" + Blanks33 + "y»'\nb: z\n")]
    [Arguments("a: '«x" + Blanks33 + Blanks17 + "y»'\nb: z\n")]
    // Quoted, behind a null word that spells the value alone or with the text after it
    [Arguments("a: [~  , \"«~\\0 ,»\"]\n")]
    [Arguments("a:\n- ~ #x\n- \"«~ #x»\"\n")]
    [Arguments("a:\n- ~\t#x\n- \"«~\t#x»\"\n")]
    [Arguments("- ~\n\n#x\n- \"«~\n\n#x»\"\n")]
    [Arguments("- ~\r\r#x\n- \"«~\r\r#x»\"\n")]
    [Arguments("a:\n- ~ #x\n- \"~ #x\"\n- «x»\n")]
    [Arguments("- ~\n- \"«~ -»\"\n")]
    [Arguments("- null\n- \"«null -»\"\n")]
    [Arguments("args:\n  - ~\n  - \"«~ -»\"\n")]
    [Arguments("? ~\n: \"«~ :»\"\n")]
    [Arguments("- ~\n--- \"«~ ---»\"\n")]
    [Arguments("- ~ \n- \"«~ »\"\n")]
    [Arguments("- [~ ]\n- \"«~ ]»\"\n")]
    [Arguments("a: [~ , \"«~ ,»\"]\n")]
    [Arguments("- &a ~\n- \"«~ -»\"\n- *a\n- \"~ -\"\n")]
    [Arguments("- &a ~\n- \"~ -\"\n- *a\n- \"«~ -»\"\n")]
    [Arguments("- !!str ~\n- \"«~ -»\"\n")]
    [Arguments("- |-\n  ~\n- \"«~»\"\n")]
    [Arguments("- >-\n  null\n- \"«null -»\"\n")]
    // Quoted, behind the header of a block scalar without lines that spells the value alone or with the text after it
    [Arguments("- > #x\n- \"«> #x»\"\n")]
    [Arguments("- >\t#x\n- \"«>\t#x»\"\n")]
    [Arguments("- >\n\n#x\n- \"«>\n\n#x»\"\n")]
    [Arguments("- >\n- \"«> -»\"\n")]
    [Arguments("- |\n- \"«| -»\"\n")]
    [Arguments("- >-\n- \"«>- -»\"\n")]
    [Arguments("- >\n- '«> -»'\n")]
    [Arguments("a:\n  - >\n  - \"«> -»\"\n")]
    [Arguments("- >\n- \"«>»\"\n")]
    [Arguments("- |+\n- \"«|+ -»\"\n")]
    [Arguments("- >2\n- \"«>2 -»\"\n")]
    // Plain in a flow collection, spelled as the header of a block scalar
    [Arguments("a: [«>»\n  , x]\n")]
    [Arguments("a: [«>»\n  , >]\n")]
    [Arguments("a: [«|-»\n  , '|-', x]\n")]
    [Arguments("a: [ # >\n  «>»\n  , x]\n")]
    [Arguments("a: [«>\n  x», y]\n")]
    // Plain in a flow collection, behind a colon in front of a flow indicator
    [Arguments("m: {os:[ # x\n    «x», y]}\n")]
    [Arguments("{a:, # x\n «x»: 1}\n")]
    [Arguments("{a:, !b «b»: 1}\n")]
    [Arguments("[[a:], # b\n «b»]\n")]
    [Arguments("{a:{ # b\n «b»: c}}\n")]
    [Arguments("[{a:}, # b\n «b»]\n")]
    // Plain that starts with a colon in front of a flow indicator, outside a flow collection
    [Arguments("- # :,x\n  «:,x»\n")]
    // Plain that the YAML parser starts at a tab, at the start of a line or behind an indicator. The value keeps the tab,
    // or starts with the folded line break when only blanks follow the tab. A long run of blanks behind the tab gives the
    // value NUL bytes for the tab and the first blanks. A search that did not try the tab would still find a value on one
    // line by its bytes. It would not find a value on two lines or with NUL bytes, and it would place a value that a later
    // quoted scalar spells at that scalar. The tab behind the colon of 'k:' is white space, and the tab on the next line
    // starts the value.
    [Arguments("a:\n  «\tx»\nb: z\n")]
    [Arguments("- «\tx»\n- z\n")]
    [Arguments("a:\n  «\tx\n  y»\nb: z\n")]
    [Arguments("- «\tx\n  y»\n- z\n")]
    [Arguments("-«\tx\n  y»\n- z\n")]
    [Arguments("- - «\tx\n    y»\n- z\n")]
    [Arguments("? «\tx\n  y»\n: z\n")]
    [Arguments("? k\n: «\tx\n  y»\n")]
    [Arguments("\uFEFF- «\tx\n  y»\n- z\n")]
    [Arguments("k:\t\n«\tx\n  y»\n")]
    [Arguments("- «\t:[]»\n- \"\\t:[]\"\n")]
    [Arguments("- «\t~»\n- \"\\t~\"\n")]
    [Arguments("- «\t\n  x\n  y»\n- z\n")]
    [Arguments("- «\t\n  :[]»\n- \" :[]\"\n")]
    [Arguments("a:\n  «\t\n\n  x»\nb: y\n")]
    [Arguments("- «\t\r\n\r\n  x»\r\n- \"\\r\\nx\"\r\n")]
    [Arguments("- «\t" + Blanks17 + "x»\n- y\n")]
    [Arguments("a:\n  «\t" + Blanks17 + "x»\nb: y\n")]
    // Quoted, behind a tab where the YAML parser does not start a plain scalar. The text from the tab spells the value as
    // plain text.
    [Arguments("[ \"x\"\t\n  , \"« »\" ]\n")]
    [Arguments("? [a]\t\n: \"« »\"\n")]
    [Arguments("a:\t\n- \"« -»\"\n")]
    [Arguments("--- \t\n- \"« -»\"\n")]
    [Arguments("[!t\t, \"«\t,»\"]\n")]
    // Quoted, behind a tab in the blanks and line breaks that the YAML parser reads as a part of the plain scalar in front
    // of them. The text from the tab spells the value as plain text.
    [Arguments("- x\n \t\n- \"« -»\"\n")]
    [Arguments("- x\r\n \t\r\n- \"« -»\"\r\n")]
    [Arguments("- a\n  - -\t\n- \"« -»\"\n")]
    [Arguments("[x\n\t\n, \"« ,»\"]\n")]
    // Plain at a tab that is not in the white space behind a plain or block scalar, so the search must not skip it: behind
    // a quoted scalar, at the start of the document, and behind an empty key at a tab that follows a plain scalar.
    [Arguments("a: \"y\"\n«\tb»: x\n")]
    [Arguments("«\tb»: x\n")]
    [Arguments("- b\n- \t:\n  «\tz»\n")]
    // Plain key that is spelled like an indicator, behind a null with an empty value. No blank follows the key, so it is not
    // an indicator. When the null ends a deeper collection, the tokenizer mark is behind the key ':' and not behind the
    // colon that follows it.
    [Arguments("a: |\n«-»: x\n")]
    [Arguments("a: |\n«?»: x\n")]
    [Arguments("a: |\n«:»: x\n")]
    [Arguments("a:\n  b: |\n«:»: x\n")]
    [Arguments("a:\n  - \t\n«:»: \":\"\n")]
    [Arguments("- a:\n    - \t\n  «:»: x\n")]
    // Quoted, behind an empty key that the YAML parser starts at a tab, with a space, a tab or a line break behind its colon.
    // The text from the tab of the key spells the value as plain text.
    [Arguments("\t: \"«\t»\"\n")]
    [Arguments("- \t: \"«\t»\"\n")]
    [Arguments("a:\n  \t: \"«\t»\"\n")]
    [Arguments("\t: \"«\t:»\"\n")]
    [Arguments("\t:\t\"«\t»\"\n")]
    [Arguments("\t:\n  \"«\t»\"\n")]
    [Arguments("\t:\r\n  \"«\t»\"\r\n")]
    // Literal
    [Arguments("a: |\n  «x\n  y\n»b: z\n")]
    [Arguments("a: |-\n  «x\n  y»\nb: z\n")]
    [Arguments("a: |+\n  «x\n\n\n»b: z\n")]
    [Arguments("a: |\n  «x\n\n    y\n»\nb: z\n")]
    [Arguments("a: |\n«\n  x\n  y\n»b: z\n")]
    [Arguments("a: |-\n«\n  x»\nb: z\n")]
    [Arguments("a: |- # c\n«\n  x»\nb: z\n")]
    [Arguments("a: |-\n«\n\n  x»\nb: z\n")]
    [Arguments("a: |-\n  «\n  x»\nb: z\n")]
    [Arguments("a: |-\r\n«\r\n  x»\r\nb: z\r\n")]
    [Arguments("a: |2\n  «  x\n  y\n»b: z\n")]
    [Arguments("a: |2\n  «  \n»b: z\n")]
    [Arguments("a: |2-\n  «  »\nb: z\n")]
    [Arguments("a: |+\n «\n\n»b: z\n")]
    [Arguments("a: |+\n«\n \n»b: z\n")]
    [Arguments("a: >2+\r\n  «\r\n \r\n»b: z\r\n")]
    [Arguments("a: |\r  «x\r  y\r»b: z\r")]
    [Arguments("a: |2\n  «\n    x\n  y\n»b: z\n")]
    [Arguments("a: |\n  «x\n \n  y\n»b: z\n")]
    [Arguments("a: |\n  «x\n     \n  y\n»b: z\n")]
    [Arguments("a: |\r\n  «x\r\n  y\r\n»b: z\r\n")]
    [Arguments("a: |\n  «x\n  y»")]
    [Arguments("a: |+\n  «x\n  y»")]
    [Arguments("a: |-\n  «x»\n\n\n")]
    [Arguments("a: | # x\n  «# x\n  x\n»b: z\n")]
    [Arguments("a: |\n  «x ''\n  \"y\"\n»b: z\n")]
    [Arguments("a: |-\n  «x\n  y»\nb: |-\n  x\n  y\n")]
    [Arguments("b: |-\n  x\n  y\na: |-\n  «x\n  y»\n")]
    [Arguments("a: |\n  x\n\"b\": «x\n  y»\n")]
    // Literal, behind a null without text, or with a tab behind the dash
    [Arguments("-\n- |-\n  «x\n  y»\n")]
    [Arguments("- \t\n- |-\n  «x\n  y»\n")]
    [Arguments("- \t# c\n- |-\n  «x\n  y»\n")]
    [Arguments("a:\n  - \t\n  - |-\n    «x\n    y»\n")]
    // Folded
    [Arguments("a: >\n  «x\n  y\n»b: z\n")]
    [Arguments("a: >-\n  «x\n  y»\nb: x y\n")]
    [Arguments("b: x y\na: >-\n  «x\n  y»\nc: z\n")]
    [Arguments("a: >- # x y\n  «x\n  y»\nb: z\n")]
    [Arguments("a: >\n  «x\n\n  y\n»b: z\n")]
    [Arguments("a: >-\n  «x\n\n\n  y»\nb: z\n")]
    [Arguments("a: >-\n  «x\n    y\n  z»\nb: z\n")]
    [Arguments("a: >-\n  «x\n\n    y\n\n  z»\nb: z\n")]
    [Arguments("a: >-\n«\n  x\n  y»\nb: z\n")]
    [Arguments("a: >-\n  «x  \n  y»\nb: z\n")]
    [Arguments("a: >-\n  «x\n     \n  y»\nb: z\n")]
    [Arguments("a: >\r\n  «x\r\n\r\n\r\n  y\r\n    z\r\n  w\r\n»\r\nb: z\r\n")]
    [Arguments("a: >+\n  «x\n  y\n\n»b: z\n")]
    [Arguments("- >-\n  «x\n  y»\n- z\n")]
    public async Task GetScalarSlice_CoversScalarInSource(string marked, bool needsAnchor = false)
    {
        var text = (needsAnchor ? "q: &x v\n" : "") + marked;
        var begin = text.IndexOf('«');
        var end = text.IndexOf('»') - 1;
        text = text.Replace("«", "", StringComparison.Ordinal).Replace("»", "", StringComparison.Ordinal);
        var source = Encoding.UTF8.GetBytes(text);
        var start = Encoding.UTF8.GetByteCount(text.AsSpan(0, begin));
        var expected = new Utf8Slice(start, Encoding.UTF8.GetByteCount(text.AsSpan(begin, end - begin)));

        await Assert.That(ReadScalarSlices(source)).Contains(expected);
    }

    // The YAML parser decodes this escape in its own way, so the text does not decode to the value (parser spec §2.6).
    [Test]
    [Arguments("a: \"\\UFFFFFF41\"\n«b»: z\n")]
    [Arguments("a: \"\\UFFFFFF41\"\nb: «x\n  y»\n")]
    [Arguments("a: \"\\UFFFFFF41\"\nb: '«z»'\n")]
    public async Task GetScalarSlice_ValueOfAnotherSpelling_IsSearchedAndDoesNotMoveTheScalarsAfterIt(string marked)
    {
        await GetScalarSlice_CoversScalarInSource(marked);
    }

    // The text in front of the scalar spells its value. Only the position of the event in the YAML parser tells that the
    // scalar starts later: a tab is white space in a flow collection, and a colon in front of a flow indicator is a value
    // indicator there.
    [Test]
    [Arguments("[ \"x\"\n\t\n  , \"« ,»\"]\n")]
    [Arguments("- [a:]\n- \"«:]»\"\n")]
    [Arguments("- [&a:]\n- \"«:]»\"\n")]
    // The YAML parser decodes this escape in its own way, so only its position finds the scalar.
    [Arguments("a: \"«\\UFFFFFF41»\"\nb: z\n")]
    public async Task GetScalarSlice_TextInFrontSpellsTheValue_CoversTheScalarAtTheParserPosition(string marked)
    {
        await GetScalarSlice_CoversScalarInSource(marked);
    }

    // In a flow collection, a colon directly behind a quoted scalar is a value indicator. Here it starts the key '::', and
    // only the position of the event in the YAML parser tells which.
    [Test]
    [Arguments(" a: \"\\\n\"«::»: y\n")]
    public async Task GetScalarSlice_ColonBehindQuotedScalar_CoversTheKeyThatStartsWithIt(string marked)
    {
        await GetScalarSlice_CoversScalarInSource(marked);
    }

    // Every scalar on its own, so that a wrong slice also shows on the scalars after it.
    [Test]
    public async Task GetScalarSlice_ScalarsOnSeveralLines_AreLocatedInOrder()
    {
        var text = "a: one\n  two\nb: one two\nc: >-\n  one\n  two\nd: 'one\n  two'\ne: |-\n\n  one\n  two\nf: one two\n";
        var source = Encoding.UTF8.GetBytes(text);

        var slices = ReadScalarSlices(source).Select(x => Encoding.UTF8.GetString(x.AsSpan(source))).ToArray();

        await Assert.That(slices).IsEquivalentTo((string[])["a", "one\n  two", "b", "one two", "c", "one\n  two", "d", "one\n  two", "e", "\n  one\n  two", "f", "one two"]);
        await Assert.That(ReadScalarSlices(source).Select(x => x.Offset)).IsInOrder();
    }

    // One flow line of many null words and other words. The reader moves behind each null word, and a try that fails at
    // one stops at the first byte that does not match. If neither held, each try would read the line to its end, and the
    // time to read it would grow with the square of its length.
    [Test]
    [Arguments("null, ", "a")]
    [Arguments("null , ", "nullable")]
    public async Task GetScalarSlice_LongFlowLineOfNullWordsAndOtherWords_IsReadInTime(string nullItem, string word)
    {
        var item = nullItem + word + new string('a', 60) + ", ";
        var source = Encoding.UTF8.GetBytes("[" + string.Concat(Enumerable.Repeat(item, 192_000)) + "z]\n");

        using var readCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var slices = await Task.Run(() => ReadScalarSlices(source)).WaitAsync(readCts.Token);

        await Assert.That(slices).Count().IsEqualTo(384_001);
    }

    // The YAML parser decodes this escape in its own way, so the first scalar is not found, and the search position stays in
    // front of it (parser spec §2.6). The search for the first null word behind it fails at that scalar. If that null word
    // did not move the search position, the search for each later one would read the same blanks again.
    [Test]
    public async Task GetScalarSlice_ManyNullWordsBehindAScalarThatIsNotFound_IsReadInTime()
    {
        var source = Encoding.UTF8.GetBytes("[" + new string(' ', 400_000) + "\"\\UFFFFFF41\"" + string.Concat(Enumerable.Repeat(", ~", 100_000)) + "]\n");

        using var readCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var slices = await Task.Run(() => ReadScalarSlices(source)).WaitAsync(readCts.Token);

        await Assert.That(slices).Count().IsEqualTo(100_001);
    }

    // One flow line of many values behind a colon in front of a flow indicator. The search for each value first tries plain
    // text at its colon, and the try fails there. If such a try read the line to its end, the time to read it would grow
    // with the square of its length.
    [Test]
    public async Task GetScalarSlice_LongFlowLineOfValuesBehindColonsInFrontOfFlowIndicators_IsReadInTime()
    {
        var source = Encoding.UTF8.GetBytes("{" + string.Concat(Enumerable.Repeat("\"k\" :[v],", 800_000)) + "}\n");

        using var readCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var slices = await Task.Run(() => ReadScalarSlices(source)).WaitAsync(readCts.Token);

        await Assert.That(slices).Count().IsEqualTo(1_600_000);
    }

    // Each item is a null with an empty value. If the reader searched on for text to leave behind, each search would read to
    // the end of the list, and the time to read the list would grow with the square of its length.
    [Test]
    public async Task GetScalarSlice_ManyItemsOfATabBehindTheDash_AreReadInTime()
    {
        var source = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("- \t\n", 100_000)) + "- x\n");

        using var readCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var slices = await Task.Run(() => ReadScalarSlices(source)).WaitAsync(readCts.Token);

        await Assert.That(slices).Count().IsEqualTo(100_001);
    }

    // Only spaces are in front of each tab on its line, so the search can try each tab as the start of a plain scalar, and
    // a try reads the white space behind the tab. If the search tried each tab, the time to read would grow with the square
    // of the number of tabs.
    [Test]
    [Arguments("[\n", "\t\n", "\" x\"]\n")]
    [Arguments("[\r\n", "\t\r\n", "\" x\"]\r\n")]
    [Arguments("[\n", " \t\n", "\" x\"]\n")]
    public async Task GetScalarSlice_ManyLinesOfATabInAFlowCollection_AreReadInTime(string head, string line, string tail)
    {
        var source = Encoding.UTF8.GetBytes(head + string.Concat(Enumerable.Repeat(line, 200_000)) + tail);

        using var readCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var slices = await Task.Run(() => ReadScalarSlices(source)).WaitAsync(readCts.Token);

        await Assert.That(slices).Count().IsEqualTo(1);
    }

    // The tabs are behind the colon of a key, where the search does not try them. If the search walked back over the tabs
    // in front of each tab to find what starts its line, the time to read would grow with the square of the number of tabs.
    [Test]
    public async Task GetScalarSlice_ManyTabsBehindTheColonOfAKey_AreReadInTime()
    {
        var source = Encoding.UTF8.GetBytes("a:" + new string('\t', 400_000) + "\n  \" x\"\n");

        using var readCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var slices = await Task.Run(() => ReadScalarSlices(source)).WaitAsync(readCts.Token);

        await Assert.That(slices).Count().IsEqualTo(2);
    }

    // The value is read before the slice too, because a parser can read a value first. The alias is replayed from the event
    // of its anchor.
    [Test]
    [Arguments("a: x" + Blanks17 + "y\n", "x" + Blanks17 + "y")]
    [Arguments("a: x" + Tabs17 + "y\n", "x" + Tabs17 + "y")]
    [Arguments("a: x\n  y" + Blanks17 + "w\n", "x y" + Blanks17 + "w")]
    [Arguments("a: x" + Blanks33 + "       y\n", "x" + Blanks33 + "       y")]
    [Arguments("a: x" + Blanks17 + "y" + Blanks33 + "       w\n", "x" + Blanks17 + "y" + Blanks33 + "       w")]
    [Arguments("a: 'x" + Blanks33 + Blanks17 + "y'\n", "x" + Blanks33 + Blanks17 + "y")]
    [Arguments("a: \"x\\t" + Blanks33 + "y\"\n", "x\t" + Blanks33 + "y")]
    [Arguments("a: 'x" + Blanks33 + "y'\n", "x" + Blanks33 + "y")]
    [Arguments("a: &q \"x" + Blanks33 + "y\"\nb: *q\n", "x" + Blanks33 + "y")]
    [Arguments("- \tx" + Blanks17 + "y\n", "\tx" + Blanks17 + "y")]
    [Arguments("- \t" + Blanks17 + "x\n", "\t" + Blanks17 + "x")]
    public async Task Reader_ScalarWithLongRunOfBlanks_ValueHasTheBlanksOfTheSource(string text, string expected)
    {
        var values = ReadValues(text);

        await Assert.That(values).IsNotEmpty();
        await Assert.That(values).All().Satisfy(x => x.IsEqualTo(expected));
    }

    // A NUL byte that the text has, or that an escape writes, is not a blank. Read as a plain scalar, the text of the block
    // scalar has a blank where its value has the NUL byte. When the lines of a scalar on more than one line are compared as
    // one text, a blank at the end of an earlier line is where the value has a NUL byte.
    [Test]
    [Arguments("a: |\n  x\n  \0y\nb: z\n", "x\n\0y\n")]
    [Arguments("a: x\0 y\nb: z\n", "x\0 y")]
    [Arguments("a: \"x\\0 y\"\nb: z\n", "x\0 y")]
    [Arguments("a: x  \n  \0y\nb: z\n", "x \0y")]
    [Arguments("a: x\n \n  \0y\nb: z\n", "x\n\0y")]
    [Arguments("a: x   \n  \0 y\nb: z\n", "x \0 y")]
    [Arguments("a: x  \n  \0\nb: z\n", "x \0")]
    [Arguments("a: x  \n  \0" + Blanks17 + "y\nb: z\n", "x \0" + Blanks17 + "y")]
    [Arguments("a: x" + Blanks17 + " \n  " + Nul16 + " y\nb: z\n", "x " + Nul16 + " y")]
    [Arguments("a: x" + Blanks17 + " \r\n  " + Nul16 + " y\r\nb: z\r\n", "x " + Nul16 + " y")]
    public async Task Reader_ScalarWithNulByte_ValueKeepsIt(string text, string expected)
    {
        var values = ReadValues(text);

        await Assert.That(values).IsNotEmpty();
        await Assert.That(values).All().Satisfy(x => x.IsEqualTo(expected));
    }

    // The YAML parser writes NUL bytes for blanks only from a buffer of 16 bytes or more. At least one blank of the run
    // follows them, so a run of blanks has at most one run of NUL bytes. In the last row, the run of NUL bytes is longer
    // than the run of blanks and the text.
    [Test]
    [Arguments("x" + Blanks17 + "y", "x" + Nul16 + " y", 19)]
    [Arguments("x" + Blanks17 + "y", "x\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0  y", 1)]
    [Arguments("x" + Blanks17 + Blanks17 + "y", "x" + Nul16 + " " + Nul16 + " y", 18)]
    [Arguments("x #", "x" + Nul16 + "y", 1)]
    public async Task MatchedLength_RunOfNulBytesWhereTheTextHasBlanks_IsBlanksOnlyWhenTheParserCanWriteIt(string text, string decoded, int expected)
    {
        var length = ScalarSourceText.MatchedLength(Encoding.UTF8.GetBytes(text), Encoding.UTF8.GetBytes(decoded), default);

        await Assert.That(length).IsEqualTo(expected);
    }

    // The scalars are not read, so the reader leaves each one. If it moved the search position to the line of the mark for
    // an empty quoted scalar, as it does for a null with an empty value, each move would read the line back to the search
    // position, and the time to read the line would grow with the square of its length.
    [Test]
    public async Task Reader_LongFlowLineOfEmptyQuotedScalarsThatAreNotRead_IsReadInTime()
    {
        var source = Encoding.UTF8.GetBytes("[" + string.Concat(Enumerable.Repeat("'', ", 1_200_000)) + "x]\n");

        using var readCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var count = await Task.Run(() =>
        {
            var scalars = 0;
            var reader = new VYamlStreamAdapter(source);
            try
            {
                while (reader.Read())
                {
                    if (reader.CurrentKind == YamlEventKind.Scalar)
                    {
                        scalars++;
                    }
                }
            }
            finally
            {
                reader.Dispose();
            }

            return scalars;
        }).WaitAsync(readCts.Token);

        await Assert.That(count).IsEqualTo(1_200_001);
    }

    [Test]
    public async Task Reader_EventThatIsNotAScalar_StringIsNull()
    {
        var strings = ReadStringsOfEventsThatAreNotScalars("a: [x]\nb: {c: d}\n");

        await Assert.That(strings).IsNotEmpty();
        await Assert.That(strings.Count(x => x is not null)).IsEqualTo(0);
    }

    private static List<string?> ReadStringsOfEventsThatAreNotScalars(string text)
    {
        var strings = new List<string?>();
        var reader = new VYamlStreamAdapter(Encoding.UTF8.GetBytes(text));
        try
        {
            while (reader.Read())
            {
                if (reader.CurrentKind != YamlEventKind.Scalar)
                {
                    strings.Add(reader.GetScalarString());
                }
            }
        }
        finally
        {
            reader.Dispose();
        }

        return strings;
    }

    // The value of each scalar longer than one character, read before and after its slice, and as a string.
    private static List<string> ReadValues(string text)
    {
        var values = new List<string>();
        var reader = new VYamlStreamAdapter(Encoding.UTF8.GetBytes(text));
        try
        {
            while (reader.Read())
            {
                if (reader.CurrentKind == YamlEventKind.Scalar)
                {
                    var value = Encoding.UTF8.GetString(reader.GetScalarUtf8());
                    _ = reader.GetScalarSlice();
                    if (value.Length > 1)
                    {
                        values.Add(value);
                        values.Add(Encoding.UTF8.GetString(reader.GetScalarUtf8()));
                        values.Add(reader.GetScalarString()!);
                    }
                }
            }
        }
        finally
        {
            reader.Dispose();
        }

        return values;
    }

    private static List<Utf8Slice> ReadScalarSlices(byte[] source)
    {
        var slices = new List<Utf8Slice>();
        var reader = new VYamlStreamAdapter(source);
        try
        {
            while (reader.Read())
            {
                if (reader.CurrentKind == YamlEventKind.Scalar)
                {
                    slices.Add(reader.GetScalarSlice());
                }
            }
        }
        finally
        {
            reader.Dispose();
        }

        return slices;
    }

    [Test]
    [Arguments("a: «x\n  y»\nb: x y\n", false)]
    [Arguments("a: \"«x\n  y»\"\nb: x y\n", true)]
    [Arguments("b: \"x y\"\na: «x\n  y»\n", false)]
    [Arguments("b: x y\na: '«x\n  y»'\n", true)]
    [Arguments("a: |-\n«\n  x»\nb: 'z'\n", false)]
    [Arguments("a: >-\n  «x\n  y»\nb: 'x y'\n", false)]
    [Arguments("a: \"«x\\uD800y»\"\nb: x\n", true)]
    [Arguments("a: {\"\":\"«b»\", c: d}\n", true)]
    [Arguments("a: {'':'«b»', c: d}\n", true)]
    [Arguments("a: [«>»\n  , \">\"]\n", false)]
    [Arguments("a: [>\n  , \"«>»\"]\n", true)]
    [Arguments("a: [«>» #c\n  , \">\"]\n", false)]
    [Arguments("- \"\\\n\"\n- \"«b»\"\n", true)]
    [Arguments("- [a:]\n- \"«:»\"\n", true)]
    [Arguments("- [&a:]\n- \"«:»\"\n", true)]
    [Arguments("- &a x\n- [*a:]\n- \"«:»\"\n", true)]
    [Arguments("- [a:,]\n- \"«:»\"\n", true)]
    [Arguments("- {a:}\n- \"«:»\"\n", true)]
    [Arguments("- {a:[]}\n- \"«:»\"\n", true)]
    [Arguments("- [a:{}]\n- \"«:»\"\n", true)]
    [Arguments("- {&a:,:}\n- \"«:,:»\"\n", true)]
    public async Task Reader_ScalarOnSeveralLines_QuotingAndStartAreThoseOfTheScalar(string marked, bool isQuoted)
    {
        var start = marked.IndexOf('«');
        var source = Encoding.UTF8.GetBytes(marked.Replace("«", "", StringComparison.Ordinal).Replace("»", "", StringComparison.Ordinal));
        var found = new List<(bool Quoted, int Offset, int Line, int Column)>();
        var reader = new VYamlStreamAdapter(source);
        try
        {
            while (reader.Read())
            {
                if (reader.CurrentKind == YamlEventKind.Scalar)
                {
                    var mark = reader.CurrentStart;
                    var quoted = reader.IsScalarQuoted();
                    var markAfter = reader.CurrentStart;
                    var slice = reader.GetScalarSlice();
                    if (slice.Offset == start)
                    {
                        found.Add((quoted, mark.Position, mark.Line, mark.Col));
                        found.Add((reader.IsScalarQuoted(), reader.CurrentStart.Position, reader.CurrentStart.Line, reader.CurrentStart.Col));
                        found.Add((quoted, markAfter.Position, markAfter.Line, markAfter.Col));
                    }
                }
            }
        }
        finally
        {
            reader.Dispose();
        }

        // The start of a quoted scalar is its opening quote.
        var offset = isQuoted ? start - 1 : start;
        var line = source.AsSpan(0, offset).Count((byte)'\n') + 1;
        var column = offset - source.AsSpan(0, offset).LastIndexOf((byte)'\n');
        await Assert.That(found.Count).IsEqualTo(3);
        await Assert.That(found.Distinct()).IsEquivalentTo([(isQuoted, offset, line, column)]);
    }

    // These values have text, so the YAML parser gives their place. The mark of the tokenizer is behind the comment, and
    // the text in front of the comment does not tell where the value starts.
    [Test]
    [Arguments("a: «'' # c\nb: x\n")]
    [Arguments("a: «\"\" # c\nb: x\n")]
    [Arguments("a: «null # c\nb: x\n")]
    [Arguments("a: «~ # c\nb: x\n")]
    [Arguments("a: «|- # c\nb: x\n")]
    // An empty entry without text is behind its dash, and not at the empty quoted scalar of the entry in front of it.
    [Arguments("- ''\n-«\n- x\n")]
    [Arguments("- \"\"\n-«\n- x\n")]
    public async Task Reader_EmptyValue_StartsAtItsText(string marked)
    {
        var expected = marked.IndexOf('«');
        var source = Encoding.UTF8.GetBytes(marked.Replace("«", "", StringComparison.Ordinal));
        var starts = new List<int>();
        var reader = new VYamlStreamAdapter(source);
        try
        {
            while (reader.Read())
            {
                if (reader.CurrentKind == YamlEventKind.Scalar)
                {
                    starts.Add(reader.CurrentStart.Position);
                }
            }
        }
        finally
        {
            reader.Dispose();
        }

        // In every case the value is the second scalar.
        await Assert.That(starts[1]).IsEqualTo(expected);
    }

    // The search position is behind the null key, so the colon in front of the empty value is taken for the colon of that
    // key and not of a key after it.
    [Test]
    public async Task Reader_EmptyValueOfNullKeyAtTheEnd_StartsBehindItsColon()
    {
        var starts = new List<(int Line, int Column)>();
        var reader = new VYamlStreamAdapter(Encoding.UTF8.GetBytes("x: 1\n~: "));
        try
        {
            while (reader.Read())
            {
                if (reader.CurrentKind == YamlEventKind.Scalar)
                {
                    starts.Add((reader.CurrentStart.Line, reader.CurrentStart.Col));
                }
            }
        }
        finally
        {
            reader.Dispose();
        }

        await Assert.That(starts[^1]).IsEqualTo((2, 3));
    }

    private const string StepHead = "on: push\njobs:\n  j:\n    runs-on: ubuntu-24.04\n    steps:\n";

    // A step after the script, longer than the script, so that a slice that is not found is not at the script.
    private const string NextStep = "      - name: the step after the script, with a long name\n        run: echo b\n";

    [Test]
    [Arguments("      - if: github.event_name == 'push' &&\n          github.actor == 'x'\n        run: echo a\n      - name: x\n        run: echo b\n")]
    [Arguments("      - if: >\n          github.event_name == 'push' &&\n\n          github.actor == 'x'\n        run: echo a\n      - name: x\n        run: echo b\n")]
    [Arguments("      - if: |\n\n          github.event_name == 'push' &&\n          github.actor == 'x'\n        run: echo a\n      - name: x\n        run: echo b\n")]
    [Arguments("      - if: github.event_name == 'push' &&\r\n          github.actor == 'x'\r\n        run: echo a\r\n")]
    public async Task IfCondRule_ValidConditionOnSeveralLines_NoDiagnostics(string steps)
    {
        using var result = new LintEngine([new IfCondRule()]).Check(Encoding.UTF8.GetBytes(StepHead + steps), "workflow.yml");

        await Assert.That(result.CopyDiagnostics()).IsEmpty();
    }

    [Test]
    [Arguments("      - if: github.event_name == 'push'" + Blanks17 + "&& github.actor == 'x'\n        run: echo a\n")]
    [Arguments("      - if: \"github.event_name == 'push'" + Blanks33 + "&& github.actor == 'x'\"\n        run: echo a\n")]
    public async Task IfCondRule_ValidConditionWithLongRunOfBlanks_NoDiagnostics(string steps)
    {
        await IfCondRule_ValidConditionOnSeveralLines_NoDiagnostics(steps);
    }

    [Test]
    [Arguments("      - if: github.event_name ==\n          'push' &&&\n        run: echo a\n", 6)]
    public async Task IfCondRule_InvalidConditionOnSeveralLines_IsReportedAtTheCondition(string steps, int line)
    {
        using var result = new LintEngine([new IfCondRule()]).Check(Encoding.UTF8.GetBytes(StepHead + steps), "workflow.yml");

        var diagnostics = result.CopyDiagnostics();
        await Assert.That(diagnostics.Length).IsGreaterThanOrEqualTo(1);
        await Assert.That(diagnostics.All(x => x.Location.StartLine >= line && x.Location.StartLine <= line + 1)).IsTrue();
    }

    [Test]
    [Arguments("      - if: github.event_name == 'push' &&\n          github.actor == 'x'\n        run: echo a\n")]
    [Arguments("      - if: >-\n\n          github.event_name == 'push' &&\n          github.actor == 'x'\n        run: echo a\n")]
    public async Task IfExprWrapperRule_ConditionOnSeveralLines_ShowsTheConditionAndOffersNoFix(string steps)
    {
        using var result = new LintEngine([new IfExprWrapperRule()]).Check(
            Encoding.UTF8.GetBytes(StepHead + steps), "workflow.yml", new LintConfig { Fix = new FixConfig { Enabled = true } });

        var diagnostic = result.CopyDiagnostics().Single();
        await Assert.That(diagnostic.Message).Contains("github.event_name == 'push' &&");
        await Assert.That(diagnostic.Message).Contains("github.actor == 'x'");
        await Assert.That(diagnostic.Message).DoesNotContain("echo");
        await Assert.That(diagnostic.Fix is null).IsTrue();
    }

    [Test]
    [Arguments("      - run: echo ${{ github.event.issue.title }}\n", 6)]
    [Arguments("      - run: echo\n          ${{ github.event.issue.title }}\n", 7)]
    [Arguments("      - run: |\n\n          echo ${{ github.event.issue.title }}\n", 8)]
    [Arguments("      - run: |- # note\n\n          echo ${{ github.event.issue.title }}\n        id: y\n", 8)]
    [Arguments("      - run: >\n          echo a\n\n          echo ${{ github.event.issue.title }}\n", 9)]
    [Arguments("      - run: echo\r\n          ${{ github.event.issue.title }}\r\n", 7)]
    public async Task TemplateInjectionRule_ScriptOnSeveralLines_IsReportedAtTheExpression(string steps, int line)
    {
        var yaml = "on: issues\n" + StepHead["on: push\n".Length..] + steps;
        using var result = new LintEngine([new TemplateInjectionRule()]).Check(Encoding.UTF8.GetBytes(yaml), "workflow.yml");

        var diagnostic = result.CopyDiagnostics().Single();
        await Assert.That(diagnostic.Location.StartLine).IsEqualTo(line);
        await Assert.That(yaml[diagnostic.Location.Start..]).StartsWith("github.event.issue.title }}");
    }

    [Test]
    [Arguments("      - run: echo ${{ github.event.issue.title }}" + Blanks17 + "done\n" + NextStep, 6)]
    [Arguments("      - run: echo" + Blanks17 + "${{ github.event.issue.title }}\n" + NextStep, 6)]
    [Arguments("      - run: \"echo" + Blanks33 + "${{ github.event.issue.title }}\"\n" + NextStep, 6)]
    public async Task TemplateInjectionRule_ScriptWithLongRunOfBlanks_IsReportedAtTheExpression(string steps, int line)
    {
        await TemplateInjectionRule_ScriptOnSeveralLines_IsReportedAtTheExpression(steps, line);
    }

    [Test]
    [Arguments("      - uses: a/b/p\n          q@0123456789abcdef0123456789abcdef01234567\n        id: z\n")]
    [Arguments("      - uses: |- # c\n\n          a/b@0123456789abcdef0123456789abcdef01234567\n        id: z\n")]
    public async Task UnpinnedUsesRule_PinnedReferenceOnSeveralLines_NoDiagnostics(string steps)
    {
        using var result = new LintEngine([new UnpinnedUsesRule()]).Check(Encoding.UTF8.GetBytes(StepHead + steps), "workflow.yml");

        await Assert.That(result.CopyDiagnostics()).IsEmpty();
    }
}
