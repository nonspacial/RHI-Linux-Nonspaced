using RHI.Desktop.Views;

namespace RHI.Core.Tests;

/// <summary>
/// #219: in Help → What's new a bare <c>&gt;</c> line (Markdown's paragraph break inside a blockquote) ends the paragraph
/// or list item like an empty line, so a paragraph after a blockquote list is its own block, not part of the last bullet.
/// Bullet continuation lines still join their bullet and the <c>&gt; [!…]</c> admonition tag stays hidden.
/// </summary>
public sealed class ChangelogTextBlocksTests
{

    // ── w8 follow-up C1–C3 ─────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task AVeryDeepQuoteLine_IsReadInLinearTime()
    {
        // C1: 200 000 markers took tens of seconds with a re-slice per marker; one index scan takes milliseconds. Bounded wait,
        // so a quadratic scan fails here instead of hanging the suite.
        var line = string.Concat(Enumerable.Repeat("> ", 200_000)) + "deep text";
        var read = Task.Run(() => ChangelogText.Blocks(line));

        var finished = await Task.WhenAny(read, Task.Delay(TimeSpan.FromSeconds(5)));
        Assert.True(finished == read, "a 200 000-deep quote line was not read within 5 s");
        Assert.Equal(new (int, string)[] { (0, "deep text") }, await read);
    }
}
