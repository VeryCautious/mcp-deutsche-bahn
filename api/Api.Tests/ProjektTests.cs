using YamlDotNet.RepresentationModel;

namespace Api.Tests;

public sealed class ProjektTests
{
    /// <summary>
    /// Die Drossel zählt im Speicher der Instanz. Eine zweite Instanz verdoppelte die Last auf
    /// Transitous, ohne dass es jemand merkt.
    /// </summary>
    [Fact]
    public void JedeUmgebung_LaeuftMitEinerInstanz()
    {
        var umgebungen = Karte(Laden("project.yaml"), "environments");
        var pipeline = Karte(Karte(Laden("azure-pipelines.yml"), "extends"), "parameters");
        var namen = ((YamlSequenceNode)pipeline.Children["environments"]).Children
            .Select(u => ((YamlMappingNode)u).Children["name"].ToString())
            .ToArray();

        Assert.NotEmpty(namen);
        Assert.All(namen, name => Assert.Equal("1", Karte(umgebungen, name).Children["maxInstances"].ToString()));
    }

    private static YamlMappingNode Laden(string datei)
    {
        var yaml = new YamlStream();
        using var reader = new StreamReader(Path.Combine(AppContext.BaseDirectory, datei));
        yaml.Load(reader);
        return (YamlMappingNode)yaml.Documents[0].RootNode;
    }

    private static YamlMappingNode Karte(YamlMappingNode knoten, string schluessel) => (YamlMappingNode)knoten.Children[schluessel];
}
