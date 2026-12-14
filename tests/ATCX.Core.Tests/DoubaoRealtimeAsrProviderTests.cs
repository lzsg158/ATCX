using ATCX.Speech.Asr;
using ATCX.Speech.Doubao;
using Xunit;

namespace ATCX.Core.Tests;

public sealed class DoubaoRealtimeAsrProviderTests
{
    [Fact]
    public async Task FailsClosedWhenApiKeyIsNotConfigured()
    {
        var previous = Environment.GetEnvironmentVariable(DoubaoAsrOptions.ApiKeyEnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable(DoubaoAsrOptions.ApiKeyEnvironmentVariable, null);
            var provider = new DoubaoRealtimeAsrProvider();
            await using var enumerator = provider.RecognizeAsync(EmptyAudio(), new AsrRequestOptions())
                .GetAsyncEnumerator();

            var error = await Assert.ThrowsAsync<InvalidOperationException>(
                async () => await enumerator.MoveNextAsync());
            Assert.Contains(DoubaoAsrOptions.ApiKeyEnvironmentVariable, error.Message);
        }
        finally
        {
            Environment.SetEnvironmentVariable(DoubaoAsrOptions.ApiKeyEnvironmentVariable, previous);
        }
    }

    private static async IAsyncEnumerable<AudioChunk> EmptyAudio()
    {
        await Task.CompletedTask;
        yield break;
    }
}
