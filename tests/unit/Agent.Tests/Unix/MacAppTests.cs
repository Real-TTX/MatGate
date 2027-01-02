using System.Buffers.Binary;
using System.Xml.Linq;
using Matgate.Agent.Unix.Screen;
using Xunit;

namespace Matgate.Agent.Tests;

// The app the screen's helper runs as on a Mac. That macOS takes it for one is a step of .github/workflows/agent.yml.
public sealed class MacAppTests
{
    [Theory]
    // Just installed, nothing allowed yet: the app is what the person is asked about.
    [InlineData(false, false, false, false, true)]
    // After the update that brings the app: a Mac that could be seen stays so.
    [InlineData(false, false, true, true, false)]
    [InlineData(false, true, true, false, false)]
    // The picture without the mouse is no step forward.
    [InlineData(true, false, true, true, false)]
    [InlineData(true, false, true, false, true)]
    [InlineData(true, false, false, true, true)]
    [InlineData(true, true, true, true, true)]
    public void TheAppIsTakenUnlessItCanDoLess(bool screen, bool input, bool bareScreen, bool bareInput, bool app) =>
        Assert.Equal(app, MacScreenApp.PrefersApp((screen, input), (bareScreen, bareInput)));

    [Fact]
    public void AnAppThatDoesNotAnswerIsNotTaken()
    {
        Assert.False(MacScreenApp.PrefersApp(null, (false, false)));
        Assert.True(MacScreenApp.PrefersApp((true, true), null));
    }

    // replayd makes a URL of the path as it is, and looks for a folder "*.app".
    [Fact]
    public void ThePathIsOneMacOsFindsTheAppIn()
    {
        Assert.DoesNotContain(' ', MacApp.Program);
        Assert.EndsWith(".app/Contents/MacOS/matgate-agent", MacApp.Program);
    }

    [Fact]
    public void TheDescriptionNamesTheAppAndWhatItWasMadeFrom()
    {
        var entries = XDocument.Parse(MacApp.Information("0.29.10.7", "60285232-639")).Root!.Element("dict")!.Elements().ToList();
        string Value(string key) => entries[entries.FindIndex(element => element.Name == "key" && element.Value == key) + 1].Value;
        Assert.Equal("MatGate Agent", Value("CFBundleDisplayName"));
        Assert.Equal("com.matgate.agent.screen", Value("CFBundleIdentifier"));
        Assert.Equal("0.29.10.7", Value("CFBundleVersion"));
        Assert.Equal("60285232-639", Value("MatgateAgentSource"));
    }

    [Fact]
    public void TheIconIsThePictureWithItsLengths()
    {
        var file = MacApp.IconFile([1, 2, 3]);
        Assert.Equal("icns"u8.ToArray(), file[..4]);
        Assert.Equal(19, BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(4)));
        Assert.Equal("ic10"u8.ToArray(), file[8..12]);
        Assert.Equal(11, BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(12)));
        Assert.Equal([1, 2, 3], file[16..]);
    }
}
