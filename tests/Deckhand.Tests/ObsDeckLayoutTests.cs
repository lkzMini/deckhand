using Deckhand.Core.Obs;

namespace Deckhand.Tests;

public sealed class ObsDeckLayoutTests
{
    [Fact]
    public void Arrange_OrdersRenamesHidesAndKeepsNewItemsVisible()
    {
        ObsDeckItem[] layout = [new("Ending", "Bye"), new("Game", Hidden: true), new("Gone")];

        var arranged = ObsDeckLayout.Arrange(["Starting", "Game", "Ending", "New"], name => name, layout);

        Assert.Equal(["Ending", "Starting", "New"], arranged.Select(entry => entry.Item));
        Assert.Equal(["Bye", null, null], arranged.Select(entry => entry.Label));
    }

    [Fact]
    public void Store_RoundTripsAndFallsBackToShowingEverything()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "obsdeck.json");
        new ObsDeckStore(path).Save(new ObsDeckLayout { Inputs = [new("Mic/Aux", "Mic")] });

        Assert.Equal("Mic", Assert.Single(new ObsDeckStore(path).Load().Inputs).Label);

        File.WriteAllText(path, "{ broken");
        Assert.Empty(new ObsDeckStore(path).Load().Inputs);
    }
}
