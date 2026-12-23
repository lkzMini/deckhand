using System.Resources;

namespace Deckhand.Agent;

/// <summary>Tray texts from Strings.resx; add Strings.es.resx for Spanish.</summary>
internal static class Strings
{
    private static readonly ResourceManager Resources = new("Deckhand.Agent.Strings", typeof(Strings).Assembly);

    public static string Get(string name) => Resources.GetString(name) ?? name;
}
