using System.Net;
using System.Text;
using ATCX.Core.Continuity;
using ATCX.Core.Plans;
using Xunit;

namespace ATCX.Core.Tests;

public class PlanManagementTests
{
    // Parser fixtures only. These tokens do not describe an actual route.
    private const string Xml = """
        <OFP><origin><icao_code>ZBAD</icao_code></origin><destination><icao_code>ZSJN</icao_code></destination>
        <params><airac>2001</airac></params><general><route>TESTA DCT TESTB</route></general>
        <navlog><fix><ident>TESTA</ident></fix><fix><ident>TESTB</ident></fix></navlog>
        <user><username>PRIVATE_NAME</username><userid>PRIVATE_ID</userid></user></OFP>
        """;
    private static readonly FlightIdentity Flight = new("ZBAD", "ZSJN", "CCA1234", "A320");

    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            => respond(request);
    }

    [Theory]
    [InlineData(AccountKind.PilotId, "123", null, "userid=123")]
    [InlineData(AccountKind.Username, "a&b", null, "username=a%26b")]
    [InlineData(AccountKind.PilotId, "123", "ARCHIVE_1", "userid=123&static_id=ARCHIVE_1")]
    public async Task UsesDocumentedQueryWithoutCredentials(AccountKind kind, string account, string? id, string query)
    {
        using var http = new HttpClient(new Handler(request =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("https://www.simbrief.com/api/xml.fetcher.php?" + query + "&client=ATCX", request.RequestUri!.AbsoluteUri);
            Assert.Null(request.Headers.Authorization);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Xml) });
        }));
        var draft = await new SimBriefReader(http).FetchAsync(kind, account, id);
        Assert.Equal("TESTA DCT TESTB", draft.Route);
        Assert.Equal(2, draft.Plan.FixIdents.Count);
        Assert.Equal("2001", draft.Plan.Navigation.PlanCycle);
    }

    [Theory]
    [InlineData(AccountKind.PilotId, "not-a-number", null)]
    [InlineData(AccountKind.Username, "guest", "ABC")]
    [InlineData(AccountKind.PilotId, "123", "abc&userid=2")]
    public async Task RejectsUnsupportedQueriesBeforeSending(AccountKind kind, string account, string? id)
    {
        using var http = new HttpClient(new Handler(_ => throw new InvalidOperationException()));
        await Assert.ThrowsAsync<ArgumentException>(() => new SimBriefReader(http).FetchAsync(kind, account, id));
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, "<error>PRIVATE_NAME</error>")]
    [InlineData(HttpStatusCode.Redirect, Xml)]
    [InlineData(HttpStatusCode.OK, "{}")]
    [InlineData(HttpStatusCode.OK, "<error>PRIVATE_NAME</error>")]
    public async Task DoesNotReturnCredentialsOrAcceptIncompleteRemoteResponse(HttpStatusCode code, string body)
    {
        using var http = new HttpClient(new Handler(_ => Task.FromResult(new HttpResponseMessage(code)
            { Content = new StringContent(body) })));
        var ex = await Assert.ThrowsAsync<InvalidDataException>(() =>
            new SimBriefReader(http).FetchAsync(AccountKind.Username, "PRIVATE_NAME"));
        Assert.DoesNotContain("PRIVATE_NAME", ex.ToString());
    }

    [Fact]
    public async Task IgnoredCancellationCannotBlockTheCaller()
    {
        var pending = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var http = new HttpClient(new Handler(_ => pending.Task));
        var reader = new SimBriefReader(http, TimeSpan.FromMilliseconds(50));
        try
        {
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                reader.FetchAsync(AccountKind.PilotId, "123").WaitAsync(TimeSpan.FromSeconds(5)));
        }
        finally { pending.TrySetCanceled(); }
    }

    [Fact]
    public async Task RejectsOversizedPayload()
    {
        using var http = new HttpClient(new Handler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new ByteArrayContent(new byte[8 * 1024 * 1024 + 1]) })));
        await Assert.ThrowsAsync<InvalidDataException>(() => new SimBriefReader(http).FetchAsync(AccountKind.PilotId, "123"));
    }

    [Fact]
    public void EditingRouteOrAirportInvalidatesNavlogAndCycle()
    {
        var source = PlanDraft.Import(Xml.Replace("</OFP>",
            "<atc><callsign>CCA1234</callsign></atc><aircraft><icao>A320</icao></aircraft></OFP>"));
        Assert.Same(source, source.Edit(Flight, " testa  dct TESTB "));
        foreach (var draft in new[] { source.Edit(Flight, "TESTB DCT TESTA"),
            source.Edit(Flight with { Destination = "TEST" }, source.Route) })
        {
            Assert.True(draft.IsManual);
            Assert.Null(draft.Plan.Navigation.PlanCycle);
            Assert.Empty(draft.Plan.FixIdents);
            Assert.Null(draft.Plan.FixEvidence);
        }
        Assert.Equal(2, source.Plan.FixIdents.Count);
        Assert.Throws<ArgumentException>(() => PlanDraft.Manual(Flight, " "));
    }

    [Fact]
    public async Task ExplicitLocalSnapshotsAreDistinctAndExcludeAccountData()
    {
        var dir = Directory.CreateTempSubdirectory("ATCX-test-");
        try
        {
            var history = new PlanHistory(dir.FullName);
            var first = await history.SaveAsync(PlanDraft.Import(Xml));
            var second = await history.SaveAsync(PlanDraft.Manual(Flight, "TESTA\nDCT TESTB"));
            Assert.NotEqual(first, second);
            Assert.Equal(2, history.Keys().Count);
            Assert.DoesNotContain("PRIVATE_", await File.ReadAllTextAsync(Path.Combine(dir.FullName, first)));
            Assert.Equal(2, (await history.RestoreAsync(first)).Plan.FixIdents.Count);
            Assert.Equal("TESTA DCT TESTB", (await history.RestoreAsync(second)).Route);
            await Assert.ThrowsAsync<ArgumentException>(() => history.RestoreAsync("../" + first));

            var path = Path.Combine(dir.FullName, "plan.json");
            await File.WriteAllTextAsync(path, """{"ofp":{"general":{"route":"testa dct testb"}}}""", Encoding.UTF8);
            Assert.Equal("TESTA DCT TESTB", (await PlanDraft.LoadAsync(path, default)).Route);
        }
        finally { dir.Delete(true); }
    }
}
