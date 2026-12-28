using System.Text.Json;

namespace PhotoLibrary.VisualChecks;

/// <summary>One thing a screen reader can read: what it is, its name, and for a checkbox its state ("true", "false", "mixed" or null).</summary>
public sealed record AccessibleNode(string Role, string Name, string? Checked);

/// <summary>Reads the answer of Chrome's DevTools command <c>Accessibility.getFullAXTree</c>.</summary>
public static class AccessibilityTree
{
    public static IReadOnlyList<AccessibleNode> Parse(JsonElement answer) =>
        [.. answer.GetProperty("nodes").EnumerateArray()
            .Where(node => !(node.TryGetProperty("ignored", out var ignored) && ignored.GetBoolean()))
            .Select(node => new AccessibleNode(Value(node, "role") ?? "", Value(node, "name") ?? "", Property(node, "checked")))];

    private static string? Value(JsonElement node, string name) =>
        node.TryGetProperty(name, out var value) && value.TryGetProperty("value", out var text) ? text.ToString() : null;

    private static string? Property(JsonElement node, string name) =>
        node.TryGetProperty("properties", out var properties)
            ? properties.EnumerateArray().Where(property => property.GetProperty("name").GetString() == name).Select(property => Value(property, "value")).FirstOrDefault()
            : null;
}
