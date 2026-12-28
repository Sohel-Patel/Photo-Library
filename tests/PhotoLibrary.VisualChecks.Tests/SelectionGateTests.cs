using System.Text.Json;
using PhotoLibrary.VisualChecks.Checks;

namespace PhotoLibrary.VisualChecks.Tests;

/// <summary>The parts of the final gate of task 5.1 that need no browser: the long press of check 2.4 and the accessibility tree of check 5.1.</summary>
public sealed class SelectionGateTests
{
    [Fact]
    public void Check24_CanSwitchTheLongPressOn_InTheRealScript()
    {
        var root = TempServer.FindRepoRoot(AppContext.BaseDirectory);
        var script = File.ReadAllText(Path.Combine(root, "src", "PhotoLibrary.UI", "wwwroot", "js", "timeline.js"));

        Assert.Contains("longPress = true;", BigLibraryStep.WithLongPress(script));
    }

    [Fact]
    public void Check24_StopsWhenTheScriptLooksDifferent() =>
        Assert.Throws<VisualCheckException>(() => BigLibraryStep.WithLongPress("export function start(dotNet) {"));

    [Fact]
    public void ScreenNodes_SayTheirWords_OrTheirDescription()
    {
        const string dump = """
            <node text="Select" class="android.widget.ToggleButton" clickable="true" bounds="[0,0][10,10]" />
            <node text="" content-desc="Cancel" class="android.widget.Button" clickable="true" bounds="[0,0][10,10]" />
            """;

        var nodes = ScreenNodes.Parse(dump);

        Assert.Equal(["Select", "Cancel"], nodes.Select(node => node.Spoken));
    }

    [Fact]
    public void AccessibilityTree_GivesNameRoleAndState_AndLeavesOutWhatIsIgnored()
    {
        const string answer = """
            {"nodes":[
              {"ignored":true,"role":{"value":"none"}},
              {"ignored":false,"role":{"value":"button"},"name":{"value":"Photo, 3 May 2025"},"properties":[{"name":"focusable","value":{"value":true}}]},
              {"ignored":false,"role":{"value":"checkbox"},"name":{"value":"Select all"},"properties":[{"name":"checked","value":{"value":"mixed"}}]}]}
            """;

        var nodes = AccessibilityTree.Parse(JsonDocument.Parse(answer).RootElement);

        Assert.Equal([new AccessibleNode("button", "Photo, 3 May 2025", null), new AccessibleNode("checkbox", "Select all", "mixed")], nodes);
    }
}
