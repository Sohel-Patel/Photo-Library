using System.Reflection;
using System.Reflection.Emit;
using PhotoLibrary.VisualChecks;
using PhotoLibrary.VisualChecks.Checks;
using PhotoLibrary.VisualChecks.Phone;

namespace PhotoLibrary.VisualChecks.Tests;

/// <summary>
/// Task 3.5e: the helpers of the phone and Release parts of check 3.5. None of it needs a phone: the scan-file script is only text, and the
/// reader of compiled assemblies is tried on tiny assemblies made right here.
/// </summary>
public sealed class PairingCheckPhoneTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "PhotoLibraryCheckTests", Guid.NewGuid().ToString("N"));

    public PairingCheckPhoneTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    /// <summary>Makes a tiny .dll with a type and a method that returns a text, like the app's own scan-file class would.</summary>
    private string MakeAssembly(string fileName, string typeName, string literal)
    {
        var builder = new PersistedAssemblyBuilder(new AssemblyName(Path.GetFileNameWithoutExtension(fileName)), typeof(object).Assembly);
        var module = builder.DefineDynamicModule("Tiny");
        var type = module.DefineType($"Tiny.Connect.{typeName}", TypeAttributes.Public | TypeAttributes.Class);
        var method = type.DefineMethod("Name", MethodAttributes.Public | MethodAttributes.Static, typeof(string), Type.EmptyTypes);
        var il = method.GetILGenerator();
        il.Emit(OpCodes.Ldstr, literal);
        il.Emit(OpCodes.Ret);
        type.CreateType();
        var path = Path.Combine(_folder, fileName);
        builder.Save(path);
        return path;
    }

    // ---- which device rows are the phone's (gate 4.6j) ----

    [Theory]
    [InlineData("Oppo F19 Pro+", true)]
    [InlineData("PC check helper", false)]
    [InlineData("Web: Chrome", false)]
    [InlineData("Visual checks (admin)", false)]
    [InlineData("Visual checks (invite)", false)]
    public void OnlyThePhonesOwnLogins_CountAsThePhonesDevices(string deviceName, bool isThePhone)
    {
        Assert.Equal(isThePhone, PairingCheck.IsPhoneDevice(deviceName, PairingApi.HelperDeviceName));
    }

    // ---- the reader of compiled assemblies (Part C) ----

    [Fact]
    public void AnAssemblyWithTheDebugClassAndItsFileName_IsFoundBothWays()
    {
        var path = MakeAssembly("WithIt.dll", "DebugScanFile", "pairing-scan.txt");

        var hits = AssemblyScan.Inspect(path, "DebugScanFile", "pairing-scan");

        Assert.Equal(["Tiny.Connect.DebugScanFile"], hits.TypeNames);
        Assert.Contains("pairing-scan.txt", hits.UserStrings);
        Assert.True(hits.RawBytesHits > 0);
        Assert.True(hits.FoundAnything);
    }

    [Fact]
    public void AnAssemblyWithOnlyTheFileNameAsText_IsFound()
    {
        var path = MakeAssembly("TextOnly.dll", "SomethingElse", "pairing-scan.txt");

        var hits = AssemblyScan.Inspect(path, "DebugScanFile", "pairing-scan");

        Assert.Empty(hits.TypeNames);
        Assert.Contains("pairing-scan.txt", hits.UserStrings);
        Assert.True(hits.FoundAnything);
    }

    [Fact]
    public void AnAssemblyWithOnlyTheTypeName_IsFound()
    {
        var path = MakeAssembly("TypeOnly.dll", "DebugScanFile", "hello");

        var hits = AssemblyScan.Inspect(path, "DebugScanFile", "pairing-scan");

        Assert.Equal(["Tiny.Connect.DebugScanFile"], hits.TypeNames);
        Assert.Empty(hits.UserStrings);
        Assert.True(hits.FoundAnything);
    }

    [Fact]
    public void AnAssemblyWithNeither_IsClean()
    {
        var path = MakeAssembly("Clean.dll", "RealScanner", "Scan cancelled.");

        var hits = AssemblyScan.Inspect(path, "DebugScanFile", "pairing-scan");

        Assert.False(hits.FoundAnything);
        Assert.Empty(hits.TypeNames);
        Assert.Empty(hits.UserStrings);
        Assert.Empty(hits.HeapNames);
        Assert.Equal(0, hits.RawBytesHits);
    }

    [Fact]
    public void AFileThatIsNotAnAssembly_IsRefusedWithAClearMessage()
    {
        var path = Path.Combine(_folder, "notes.dll");
        File.WriteAllText(path, "this is only text");

        Assert.ThrowsAny<Exception>(() => AssemblyScan.Inspect(path, "DebugScanFile", "pairing-scan"));
    }

    [Fact]
    public void CountingBytes_CountsEveryPlace_NotOverlapping()
    {
        var data = "xxabxxabxab"u8.ToArray();

        Assert.Equal(3, AssemblyScan.Count(data, "ab"u8.ToArray()));
        Assert.Equal(0, AssemblyScan.Count(data, "zz"u8.ToArray()));
        Assert.Equal(0, AssemblyScan.Count(data, []));
    }

    [Fact]
    public void FindingTheAppAssemblies_TakesPhotoLibraryDllsInAnyFolder_AndSkipsReferenceAssemblies()
    {
        var bin = Directory.CreateDirectory(Path.Combine(_folder, "bin")).FullName;
        var linked = Directory.CreateDirectory(Path.Combine(_folder, "obj", "linked")).FullName;
        var reference = Directory.CreateDirectory(Path.Combine(_folder, "obj", "ref")).FullName;
        File.WriteAllText(Path.Combine(bin, "PhotoLibrary.Mobile.dll"), "");
        File.WriteAllText(Path.Combine(bin, "Microsoft.Maui.dll"), "");
        File.WriteAllText(Path.Combine(linked, "PhotoLibrary.UI.dll"), "");
        File.WriteAllText(Path.Combine(reference, "PhotoLibrary.Mobile.dll"), "");

        var found = AssemblyScan.FindAppAssemblies(bin, Path.Combine(_folder, "obj"), Path.Combine(_folder, "no-such-folder"));

        Assert.Equal(2, found.Count);
        Assert.All(found, file => Assert.StartsWith("PhotoLibrary.", Path.GetFileName(file)));
        Assert.DoesNotContain(found, file => file.Contains($"{Path.DirectorySeparatorChar}ref{Path.DirectorySeparatorChar}"));
    }

    // ---- the Debug scan file written through the phone's shell ----

    [Fact]
    public void TheScanFileScript_PutsABackslashBeforeEveryCharacterTheShellWouldActOn()
    {
        var script = PhoneInput.ScanFileScript("http://127.0.0.1:5999/pair#v=1&id=ab&code=X%3A&also=a b");

        Assert.Equal(
            @"mkdir -p files; printf %s http://127.0.0.1:5999/pair\#v=1\&id=ab\&code=X\%3A\&also=a\ b > files/pairing-scan.txt",
            script);
    }

    [Fact]
    public void TheScanFileScript_KeepsPlainLettersDigitsAndTheLinkSignsAsTheyAre()
    {
        var script = PhoneInput.ScanFileScript("Abc-123_x.y:/z=");

        Assert.Equal("mkdir -p files; printf %s Abc-123_x.y:/z= > files/pairing-scan.txt", script);
    }

    [Theory]
    [InlineData("it's")]
    [InlineData("two\nlines")]
    [InlineData("tab\there")]
    [InlineData("caf\u00e9")]
    public void TheScanFileScript_RefusesTextItCannotCarrySafely(string text)
    {
        Assert.Throws<VisualCheckException>(() => PhoneInput.ScanFileScript(text));
    }

    [Fact]
    public void TheScanFileName_IsTheOneTheAppReads()
    {
        // The app's DebugScanFile.FileName is "pairing-scan.txt" (a Mobile.Tests test reads the app's file as text).
        Assert.Equal("pairing-scan.txt", PhoneInput.ScanFileName);
    }

    // ---- which parts of check 3.5 run ----

    [Theory]
    [InlineData(null, "ABC")]
    [InlineData("", "ABC")]
    [InlineData("  ", "ABC")]
    [InlineData("b", "B")]
    [InlineData("ac", "AC")]
    [InlineData("bb", "B")]
    [InlineData("xyz", "")]
    [InlineData("ABC", "ABC")]
    public void TheCheckRunsAllPartsUnlessAskedForSome(string? setting, string expected)
    {
        Assert.Equal(expected, PairingCheck.PartsToRun(setting));
    }
}
