using System.Globalization;
using System.Text;

namespace PhotoLibrary.VisualChecks.Phone;

/// <summary>
/// The list of everything check 3.R and 3.R-web found: which pretend phone, which screen, which rule, and the screenshot. It is written
/// as <c>report.md</c> in the check's screenshot folder. The same problem on several phones is ONE entry with the list of phones.
/// </summary>
public sealed class ScreenFitReport(string title)
{
    private sealed record Finding(string Device, string Profile, string Screen, LayoutProblem Problem, string? Screenshot, bool Warning);

    private readonly List<Finding> _findings = [];
    private readonly List<(string Device, string Profile, string Screen)> _measured = [];
    private readonly List<string> _notes = [];
    private readonly List<string> _skipped = [];

    public int ProblemCount => _findings.Count(finding => !finding.Warning);

    public int WarningCount => _findings.Count(finding => finding.Warning);

    public int ScreensMeasured => _measured.Count;

    /// <summary>One screen was measured (even if nothing is wrong): the number of screens is in the report.</summary>
    public void Measured(string device, string profile, string screen) => _measured.Add((device, profile, screen));

    public void Add(string device, string profile, string screen, IEnumerable<LayoutProblem> problems, string? screenshot, bool warning = false)
    {
        foreach (var problem in problems)
        {
            // The same line twice on one screen (the same box found twice) is one line.
            if (!_findings.Any(f => f.Device == device && f.Profile == profile && f.Screen == screen && f.Problem == problem))
            {
                _findings.Add(new Finding(device, profile, screen, problem, screenshot, warning));
            }
        }
    }

    public void Note(string text) => _notes.Add(text);

    public void Skipped(string text) => _skipped.Add(text);

    /// <summary>The problems as plain lines for the console: "R4  P3 Photos: text".</summary>
    public IEnumerable<string> ConsoleLines() =>
        _findings.Where(finding => !finding.Warning)
            .Select(finding => $"{finding.Problem.Rule}  {finding.Device} {finding.Profile} / {finding.Screen}: {finding.Problem.Title}");

    public string ToMarkdown(string intro)
    {
        var text = new StringBuilder();
        text.AppendLine(CultureInfo.InvariantCulture, $"# {title}");
        text.AppendLine();
        text.AppendLine(intro);
        text.AppendLine();
        text.AppendLine(CultureInfo.InvariantCulture, $"**{ProblemCount} problems** (rules R1 to R9) on **{_measured.Count} screens**, {WarningCount} warnings, {_skipped.Count} things skipped.");
        text.AppendLine();

        foreach (var note in _notes)
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"- {note}");
        }

        if (_notes.Count > 0)
        {
            text.AppendLine();
        }

        // ---- summary per rule ----
        text.AppendLine("## Summary per rule");
        text.AppendLine();
        text.AppendLine("| Rule | What | Different problems | Seen in (device / pretend phone / screen) |");
        text.AppendLine("| --- | --- | --- | --- |");
        foreach (var (rule, what) in RuleNames)
        {
            var found = _findings.Where(finding => !finding.Warning && finding.Problem.Rule == rule).ToList();
            text.AppendLine(CultureInfo.InvariantCulture,
                $"| {rule} | {what} | {found.Select(f => f.Problem.Key).Distinct().Count()} | {found.Select(f => $"{f.Device}/{f.Profile}/{f.Screen}").Distinct().Count()} |");
        }

        text.AppendLine();

        // ---- the problems, grouped ----
        text.AppendLine("## Problems");
        text.AppendLine();
        var groups = _findings.Where(finding => !finding.Warning)
            .GroupBy(finding => finding.Problem.Key)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .ToList();
        if (groups.Count == 0)
        {
            text.AppendLine("None.");
            text.AppendLine();
        }

        var number = 0;
        foreach (var group in groups)
        {
            number++;
            var first = group.First();
            text.AppendLine(CultureInfo.InvariantCulture, $"### {number}. [{first.Problem.Rule}] {first.Problem.Title}");
            text.AppendLine();
            foreach (var where in group.GroupBy(finding => $"{finding.Device} / {finding.Profile}"))
            {
                var screens = string.Join(", ", where.Select(finding => finding.Screen).Distinct());
                var example = where.First();
                text.AppendLine(CultureInfo.InvariantCulture, $"- **{where.Key}**: {screens}. {example.Problem.Detail}{(example.Screenshot is null ? "" : $" Screenshot: `{example.Screenshot}`")}");
            }

            text.AppendLine();
        }

        // ---- warnings ----
        var warnings = _findings.Where(finding => finding.Warning).GroupBy(finding => finding.Problem.Key).ToList();
        if (warnings.Count > 0)
        {
            text.AppendLine("## Warnings (controls we do not own)");
            text.AppendLine();
            foreach (var group in warnings)
            {
                var first = group.First();
                text.AppendLine(CultureInfo.InvariantCulture, $"- [{first.Problem.Rule}] {first.Problem.Title}: {first.Problem.Detail} (on {group.Select(f => f.Profile).Distinct().Count()} pretend phone(s))");
            }

            text.AppendLine();
        }

        // ---- skipped ----
        if (_skipped.Count > 0)
        {
            text.AppendLine("## Skipped");
            text.AppendLine();
            foreach (var skipped in _skipped)
            {
                text.AppendLine(CultureInfo.InvariantCulture, $"- {skipped}");
            }

            text.AppendLine();
        }

        // ---- every pretend phone ----
        text.AppendLine("## Screens measured");
        text.AppendLine();
        text.AppendLine("| Device | Pretend phone | Screens | Problems |");
        text.AppendLine("| --- | --- | --- | --- |");
        foreach (var phone in _measured.GroupBy(m => (m.Device, m.Profile)))
        {
            var count = _findings.Count(f => !f.Warning && f.Device == phone.Key.Device && f.Profile == phone.Key.Profile);
            text.AppendLine(CultureInfo.InvariantCulture, $"| {phone.Key.Device} | {phone.Key.Profile} | {phone.Count()} | {count} |");
        }

        return text.ToString();
    }

    private static readonly (string Rule, string What)[] RuleNames =
    [
        ("R1", "Not off the screen"),
        ("R2", "Not cut off"),
        ("R3", "Nothing overlaps"),
        ("R4", "Safe area (bars, camera) and no double gap"),
        ("R5", "Edge colours and visible icons"),
        ("R6", "Keyboard does not hide the field"),
        ("R7", "Buttons at least 44 x 44 dp"),
        ("R8", "Text follows the person's text size setting"),
        ("R9", "A question dialog fits on the screen"),
        ("R0", "The check could not reach the screen (a tap did nothing, a page did not load)"),
    ];
}
