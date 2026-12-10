using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text;

namespace PhotoLibrary.VisualChecks.Phone;

/// <summary>What <see cref="AssemblyScan.Inspect"/> found in one compiled assembly.</summary>
/// <param name="File">The file that was read.</param>
/// <param name="TypeNames">Types whose name is the one asked for (read from the assembly's metadata).</param>
/// <param name="UserStrings">String literals in the code that contain the text asked for (the metadata's user-string heap).</param>
/// <param name="HeapNames">Names in the metadata's string heap that contain the type name or the text (types, methods, fields, attributes).</param>
/// <param name="RawBytesHits">Times the type name or the text is found as plain bytes anywhere in the file (UTF-8 and UTF-16): a second look that does not trust the metadata reader.</param>
public sealed record AssemblyHits(string File, IReadOnlyList<string> TypeNames, IReadOnlyList<string> UserStrings, IReadOnlyList<string> HeapNames, int RawBytesHits)
{
    /// <summary>True when the assembly holds the type, the text, or any trace of either.</summary>
    public bool FoundAnything => TypeNames.Count > 0 || UserStrings.Count > 0 || HeapNames.Count > 0 || RawBytesHits > 0;

    public override string ToString() =>
        $"{Path.GetFileName(File)}: {TypeNames.Count} type(s), {UserStrings.Count} string literal(s), {HeapNames.Count} name(s), {RawBytesHits} raw byte hit(s)";
}

/// <summary>
/// Reads a compiled .NET assembly with <c>System.Reflection.Metadata</c> and says whether it holds a type name or a text (task 3.5, part C:
/// the Release app must have no trace of the Debug-only scan file). The source text cannot prove what the compiler made, this can.
/// </summary>
public static class AssemblyScan
{
    /// <param name="path">A compiled assembly (a .dll).</param>
    /// <param name="typeName">The simple name of the type, for example <c>DebugScanFile</c>.</param>
    /// <param name="text">A text that must not be a string literal either, for example <c>pairing-scan</c>.</param>
    public static AssemblyHits Inspect(string path, string typeName, string text)
    {
        var bytes = File.ReadAllBytes(path);
        var types = new List<string>();
        var userStrings = new List<string>();
        var heapNames = new List<string>();

        using (var pe = new PEReader(new MemoryStream(bytes)))
        {
            if (!pe.HasMetadata)
            {
                throw new VisualCheckException($"{path} is not a .NET assembly (it has no metadata).");
            }

            var reader = pe.GetMetadataReader();

            foreach (var handle in reader.TypeDefinitions)
            {
                var type = reader.GetTypeDefinition(handle);
                if (reader.GetString(type.Name) == typeName)
                {
                    types.Add($"{reader.GetString(type.Namespace)}.{typeName}");
                }
            }

            // Every string literal of the code (the "#US" heap).
            for (var handle = reader.GetNextHandle(default(UserStringHandle)); !handle.IsNil; handle = reader.GetNextHandle(handle))
            {
                var value = reader.GetUserString(handle);
                if (value.Contains(text, StringComparison.Ordinal) || value.Contains(typeName, StringComparison.Ordinal))
                {
                    userStrings.Add(value);
                }
            }

            // Every name (the "#Strings" heap): a type, method, field or attribute with that name.
            for (var handle = reader.GetNextHandle(default(StringHandle)); !handle.IsNil; handle = reader.GetNextHandle(handle))
            {
                var value = reader.GetString(handle);
                if (value.Contains(typeName, StringComparison.Ordinal) || value.Contains(text, StringComparison.Ordinal))
                {
                    heapNames.Add(value);
                }
            }
        }

        var raw = Count(bytes, Encoding.UTF8.GetBytes(typeName)) + Count(bytes, Encoding.UTF8.GetBytes(text))
            + Count(bytes, Encoding.Unicode.GetBytes(typeName)) + Count(bytes, Encoding.Unicode.GetBytes(text));
        return new AssemblyHits(path, types, userStrings, heapNames, raw);
    }

    /// <summary>How many times <paramref name="pattern"/> is in <paramref name="data"/> (not counting overlaps).</summary>
    internal static int Count(byte[] data, byte[] pattern)
    {
        if (pattern.Length == 0)
        {
            return 0;
        }

        var count = 0;
        var from = 0;
        while (from <= data.Length - pattern.Length)
        {
            var found = data.AsSpan(from).IndexOf(pattern);
            if (found < 0)
            {
                break;
            }

            count++;
            from += found + pattern.Length;
        }

        return count;
    }

    /// <summary>
    /// The app's own compiled assemblies (<c>PhotoLibrary.*.dll</c>) under the given folders, one per file name and folder, newest folder
    /// layouts included (a build can leave the same assembly in <c>bin</c> and in <c>obj</c>: both are read).
    /// </summary>
    public static IReadOnlyList<string> FindAppAssemblies(params string[] folders) =>
    [
        .. folders.Where(Directory.Exists)
            .SelectMany(folder => Directory.EnumerateFiles(folder, "PhotoLibrary.*.dll", SearchOption.AllDirectories))
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}ref{Path.DirectorySeparatorChar}", StringComparison.Ordinal)) // reference assemblies hold no code
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase),
    ];
}
