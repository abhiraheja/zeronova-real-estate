namespace ZeroNovaRealEstate.Tests;

/// <summary>PS-1.4: Core's machine doors (<c>/internal/…</c>) answer only on the network's own name, never on a public host.</summary>
public sealed class InternalPathsGateTests
{
    [Fact]
    public void The_machine_doors_answer_only_on_the_networks_own_name()
    {
        var dir = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(dir, "ZeroNovaRealEstate.Api", "Program.cs"))) dir = Path.GetDirectoryName(dir)!;
        var program = File.ReadAllText(Path.Combine(dir, "ZeroNovaRealEstate.Api", "Program.cs"));
        var gate = program.IndexOf("app.UseInternalPathsOnInternalHostsOnly();", StringComparison.Ordinal);
        Assert.True(gate > 0, "Program.cs must keep /internal/* off public hosts (PS-1.4).");
        Assert.True(gate < program.IndexOf("app.MapUsageEndpoints();", StringComparison.Ordinal));
        Assert.True(gate < program.IndexOf("app.MapPrivacyEndpoints();", StringComparison.Ordinal));
    }
}
