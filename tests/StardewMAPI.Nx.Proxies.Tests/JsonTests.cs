using Xunit;

namespace StardewMAPI.Nx.Proxies.Tests;

public sealed class JsonTests
{
    [Fact]
    public void ScanReport_RoundTripsThroughSourceGeneratedJson()
    {
        ApiScanReport report = ProxyTestData.ScanConsumer().Report;
        string json = ProxiesJson.SerializeScanReport(report);

        Assert.DoesNotContain("\r\n", json, StringComparison.Ordinal);
        Assert.Contains("\"schema\": \"stardewmapi-nx.api-proxies-scan/1\"", json, StringComparison.Ordinal);
        Assert.Contains("\"interfaceFullName\": \"FixtureConsumerMod.IComplexApi\"", json, StringComparison.Ordinal);
        Assert.Contains("\"requestedUniqueId\": \"fixture.complex\"", json, StringComparison.Ordinal);
        Assert.Contains("\"interfaceResolved\": true", json, StringComparison.Ordinal);
        Assert.Contains("\"requestCount\": 5", json, StringComparison.Ordinal);
        Assert.Contains("\"providerCount\": 0", json, StringComparison.Ordinal);
        Assert.DoesNotContain("\"modUniqueId\"", json, StringComparison.Ordinal);

        ApiScanReport? roundTrip = ProxiesJson.DeserializeScanReport(json);
        Assert.NotNull(roundTrip);
        Assert.Equal(json, ProxiesJson.SerializeScanReport(roundTrip!));
        Assert.Equal(report.Schema, roundTrip!.Schema);
        Assert.Equal(5, roundTrip.Requests.Count);
        Assert.Equal(report.Requests.Select(request => request.InterfaceFullName), roundTrip.Requests.Select(request => request.InterfaceFullName));
        Assert.Equal(report.Requests.Select(request => request.RequestedUniqueId), roundTrip.Requests.Select(request => request.RequestedUniqueId));
        Assert.Single(roundTrip.Assemblies);
        Assert.Empty(roundTrip.Providers);
        Assert.Empty(roundTrip.Diagnostics);
    }

    [Fact]
    public void Plan_RoundTripsAndUsesCamelCaseEnumStrings()
    {
        ApiProxyPlan plan = ProxyTestData.ScanConsumer().Plan;
        string json = ProxiesJson.SerializePlan(plan);

        Assert.Contains("\"schema\": \"stardewmapi-nx.api-proxies-plan/2\"", json, StringComparison.Ordinal);
        Assert.Contains("\"kind\": \"Method\"", json, StringComparison.Ordinal);
        Assert.Contains("\"kind\": \"Property\"", json, StringComparison.Ordinal);
        Assert.Contains("\"kind\": \"Event\"", json, StringComparison.Ordinal);
        Assert.Contains("\"modifier\": \"Out\"", json, StringComparison.Ordinal);
        Assert.Contains("\"modifier\": \"In\"", json, StringComparison.Ordinal);
        Assert.Contains("\"isOptional\": true", json, StringComparison.Ordinal);
        Assert.Contains("\"typeParameters\"", json, StringComparison.Ordinal);
        Assert.Contains("\"returnsByRef\"", json, StringComparison.Ordinal);

        ApiProxyPlan? roundTrip = ProxiesJson.DeserializePlan(json);
        Assert.NotNull(roundTrip);
        Assert.Equal(json, ProxiesJson.SerializePlan(roundTrip!));
        Assert.Equal(plan.Interfaces.Select(entry => entry.InterfaceFullName), roundTrip!.Interfaces.Select(entry => entry.InterfaceFullName));

        ApiProxyPlanEntry complex = Assert.Single(roundTrip.Interfaces, entry => entry.InterfaceFullName == "FixtureConsumerMod.IComplexApi");
        Assert.Equal(13, complex.Members.Count);
        ApiMemberPlan reshape = Assert.Single(complex.Members, member => member.Name == "Reshape");
        Assert.Equal(
            [ApiParameterModifier.None, ApiParameterModifier.Out, ApiParameterModifier.Ref, ApiParameterModifier.In],
            reshape.Parameters.Select(parameter => parameter.Modifier).ToArray());
        Assert.Equal(["input", "label", "flag", "seed"], reshape.Parameters.Select(parameter => parameter.Name).ToArray());

        ApiProxyPlanEntry generic = Assert.Single(roundTrip.Interfaces, entry => entry.InterfaceFullName == "FixtureConsumerMod.IGenericApi<string>");
        ApiMemberPlan convert = Assert.Single(generic.Members, member => member.Name == "Convert");
        Assert.Equal(["TOut"], convert.TypeParameters.Select(parameter => parameter.Name).ToArray());
        Assert.Equal("string", Assert.Single(convert.Parameters).Type);
    }

    [Fact]
    public async Task GenerationResult_RoundTripsAndOmitsSource()
    {
        using var temp = new TempDirectory("json-result");
        ApiProxyGenerationResult result = await ApiProxyBuilder.GenerateAsync(new ApiProxyGenerationOptions
        {
            AssemblyPaths = [ProxyTestData.ConsumerModPath],
            OutputDirectory = temp.PathOf("out"),
            SearchDirectories = [ProxyTestData.TestBinDirectory],
        });

        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        Assert.NotNull(result.ReportPath);
        Assert.NotNull(result.SourcePath);
        Assert.True(File.Exists(result.ReportPath));
        Assert.True(File.Exists(result.SourcePath));

        string artifact = File.ReadAllText(result.ReportPath!);
        Assert.Equal(ProxiesJson.SerializeGenerationResult(result) + "\n", artifact);
        Assert.DoesNotContain("\"source\"", artifact, StringComparison.Ordinal);
        Assert.Contains("\"schema\": \"stardewmapi-nx.api-proxies/1\"", artifact, StringComparison.Ordinal);
        Assert.Contains("\"filesWritten\"", artifact, StringComparison.Ordinal);
        Assert.Contains("\"success\": true", artifact, StringComparison.Ordinal);
        Assert.DoesNotContain("\r\n", artifact, StringComparison.Ordinal);

        ApiProxyGenerationResult? roundTrip = ProxiesJson.DeserializeGenerationResult(artifact);
        Assert.NotNull(roundTrip);
        Assert.True(roundTrip!.Success);
        Assert.Null(roundTrip.Source);
        Assert.Equal(5, roundTrip.Plan.Interfaces.Count);
        Assert.Equal(5, roundTrip.Report.Requests.Count);
        Assert.Equal(result.FilesWritten, roundTrip.FilesWritten);
        Assert.Equal(result.SourcePath, roundTrip.SourcePath);
        Assert.Equal(result.ReportPath, roundTrip.ReportPath);
        Assert.Equal(artifact, ProxiesJson.SerializeGenerationResult(roundTrip) + "\n");
    }
}
