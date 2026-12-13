using Noctera.Core.Suggestions;
using Xunit;

namespace Noctera.Core.Tests;

public class SuggestionTests
{
    private sealed class FakeSender(bool ready, int failAfter = int.MaxValue) : ISuggestionSender
    {
        public List<Suggestion> Sent { get; } = [];
        public bool IsReady => ready;
        public Task<bool> SendAsync(Suggestion s, CancellationToken ct = default)
        {
            if (Sent.Count >= failAfter) return Task.FromResult(false);
            Sent.Add(s);
            return Task.FromResult(true);
        }
    }

    private static string TempFile() => Path.Combine(Path.GetTempPath(), "noctera-tests", Guid.NewGuid() + ".json");

    private static Suggestion S(string text) => new(SuggestionKind.Idea, text, null, "0.1.42", DateTimeOffset.Now);

    [Fact]
    public async Task Keeps_suggestions_until_they_are_sent()
    {
        var box = new SuggestionOutbox(TempFile());
        box.Add(S("one"));
        box.Add(S("two"));
        box.Add(S("three"));

        Assert.Equal(0, await box.FlushAsync(new FakeSender(ready: false)));
        Assert.Equal(3, box.Pending().Count);

        var flaky = new FakeSender(ready: true, failAfter: 1);
        Assert.Equal(1, await box.FlushAsync(flaky));
        Assert.Equal(["two", "three"], box.Pending().Select(p => p.Text));

        Assert.Equal(2, await box.FlushAsync(new FakeSender(ready: true)));
        Assert.Empty(box.Pending());
    }
}
