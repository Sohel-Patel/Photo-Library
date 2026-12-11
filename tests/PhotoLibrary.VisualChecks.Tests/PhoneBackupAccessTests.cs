using PhotoLibrary.VisualChecks;
using PhotoLibrary.VisualChecks.Checks;
using PhotoLibrary.VisualChecks.Phone;

namespace PhotoLibrary.VisualChecks.Tests;

/// <summary>Task 3.8b: the pure helpers of check 3.8 part A (reading Android's permission question, reading the Debug page's answers). No phone.</summary>
public sealed class PhoneBackupAccessTests
{
    // A made-up "uiautomator dump" of the stock Android question (Android 13), with the buttons' real ids.
    private const string StockQuestion =
        "<?xml version='1.0' encoding='UTF-8' standalone='yes' ?><hierarchy rotation=\"0\">" +
        "<node index=\"0\" text=\"\" resource-id=\"\" class=\"android.widget.FrameLayout\" package=\"com.google.android.permissioncontroller\" clickable=\"false\" bounds=\"[0,0][1080,2400]\">" +
        "<node index=\"0\" text=\"Allow PhotoLibrary to access photos and videos on this device?\" resource-id=\"com.android.permissioncontroller:id/permission_message\" class=\"android.widget.TextView\" package=\"com.google.android.permissioncontroller\" clickable=\"false\" bounds=\"[100,800][980,1000]\" />" +
        "<node index=\"1\" text=\"Allow\" resource-id=\"com.android.permissioncontroller:id/permission_allow_button\" class=\"android.widget.Button\" package=\"com.google.android.permissioncontroller\" clickable=\"true\" bounds=\"[100,1100][980,1220]\" />" +
        "<node index=\"2\" text=\"Don&apos;t allow\" resource-id=\"com.android.permissioncontroller:id/permission_deny_button\" class=\"android.widget.Button\" package=\"com.google.android.permissioncontroller\" clickable=\"true\" bounds=\"[100,1240][980,1360]\" />" +
        "</node></hierarchy>";

    // Android 14+: the photos question has three answers.
    private const string PhotosQuestion14 =
        "<hierarchy><node text=\"Select photos and videos\" resource-id=\"com.android.permissioncontroller:id/permission_allow_selected_button\" package=\"p\" clickable=\"true\" bounds=\"[10,100][110,200]\" />" +
        "<node text=\"Allow all\" resource-id=\"com.android.permissioncontroller:id/permission_allow_all_button\" package=\"p\" clickable=\"true\" bounds=\"[10,300][110,400]\" />" +
        "<node text=\"Don&apos;t allow\" resource-id=\"com.android.permissioncontroller:id/permission_deny_button\" package=\"p\" clickable=\"true\" bounds=\"[10,500][110,600]\" /></hierarchy>";

    // A phone maker's own window: no known ids, only words.
    private const string OtherMakerQuestion =
        "<hierarchy><node text=\"Do you want to allow the app to access photos?\" resource-id=\"\" package=\"com.maker.permission\" clickable=\"false\" bounds=\"[0,0][1080,300]\" />" +
        "<node text=\"Allow\" resource-id=\"com.maker.permission:id/ok\" package=\"com.maker.permission\" clickable=\"true\" bounds=\"[0,1000][1080,1100]\" />" +
        "<node text=\"Deny\" resource-id=\"com.maker.permission:id/no\" package=\"com.maker.permission\" clickable=\"true\" bounds=\"[0,1100][1080,1200]\" /></hierarchy>";

    private const string NoQuestion =
        "<hierarchy><node text=\"Set up backup\" resource-id=\"\" package=\"com.suhel.photos\" clickable=\"false\" bounds=\"[0,100][1080,200]\" />" +
        "<node text=\"Allow photos and videos\" resource-id=\"\" package=\"com.suhel.photos\" clickable=\"true\" bounds=\"[0,300][1080,400]\" /></hierarchy>";

    [Fact]
    public void TheStockQuestion_IsFound_WithTheMiddleOfEachButton()
    {
        Assert.True(PermissionDialog.IsShown(StockQuestion));
        Assert.Equal((540, 1160), PermissionDialog.Find(StockQuestion, PermissionButton.Allow)!.Middle);
        Assert.Equal((540, 1300), PermissionDialog.Find(StockQuestion, PermissionButton.Deny)!.Middle);
        Assert.Equal("com.google.android.permissioncontroller", PermissionDialog.PackageOf(StockQuestion));
    }

    [Fact]
    public void TheDontAllowWords_AreReadWithTheirApostrophe()
    {
        Assert.Equal("Don't allow", PermissionDialog.Find(StockQuestion, PermissionButton.Deny)!.Text);
    }

    [Fact]
    public void ThePhotosQuestionOfAndroid14_HasThreeDifferentButtons()
    {
        Assert.Equal((60, 150), PermissionDialog.Find(PhotosQuestion14, PermissionButton.SelectPhotos)!.Middle);
        Assert.Equal((60, 350), PermissionDialog.Find(PhotosQuestion14, PermissionButton.AllowAll)!.Middle);
        Assert.Equal((60, 550), PermissionDialog.Find(PhotosQuestion14, PermissionButton.Deny)!.Middle);
        Assert.Null(PermissionDialog.Find(PhotosQuestion14, PermissionButton.Allow)); // "Allow all" is not the plain "Allow"
    }

    [Fact]
    public void APhoneMakersWindow_IsFoundByItsWords_WhenItsIdsAreNotKnown()
    {
        Assert.True(PermissionDialog.IsShown(OtherMakerQuestion));
        Assert.Equal((540, 1050), PermissionDialog.Find(OtherMakerQuestion, PermissionButton.Allow)!.Middle);
        Assert.Equal((540, 1150), PermissionDialog.Find(OtherMakerQuestion, PermissionButton.Deny)!.Middle);
    }

    [Fact]
    public void TheAppsOwnButton_AllowPhotosAndVideos_IsNotTakenForTheQuestion()
    {
        // The app's own button has "Allow" in it; only a button whose WHOLE text is "Allow" (or a known id) is the system's.
        Assert.False(PermissionDialog.IsShown(NoQuestion));
        Assert.Null(PermissionDialog.Find(NoQuestion, PermissionButton.Allow));
    }

    [Fact]
    public void AnEmptyOrBrokenDump_ShowsNoQuestion()
    {
        Assert.False(PermissionDialog.IsShown(""));
        Assert.False(PermissionDialog.IsShown("<hierarchy></hierarchy>"));
        Assert.Empty(PermissionDialog.Nodes("<node text=\"x\" />")); // no bounds: not on the screen
    }

    [Fact]
    public void Describe_ListsTheClickableWords_ForAReport()
    {
        var text = PermissionDialog.Describe(StockQuestion);

        Assert.Contains("permission_allow_button=\"Allow\"", text);
        Assert.Contains("permission_deny_button=\"Don't allow\"", text);
    }

    [Fact]
    public void AMediaAnswer_IsSplitIntoItsWordAndItsValues()
    {
        var answer = MediaAnswer.Parse("found name=PL38-place-1.jpg id=external_primary/42 size=1234567 taken=none pending=false count=1");

        Assert.Equal("found", answer.Word);
        Assert.False(answer.Problem);
        Assert.Equal("external_primary/42", answer["id"]);
        Assert.Equal(1_234_567, answer.Number("size"));
        Assert.False(answer.Flag("pending"));
        Assert.Equal("none", answer["taken"]);
        Assert.Equal("", answer["missing"]);
        Assert.Equal(-1, answer.Number("taken")); // not a number: -1, never an exception
    }

    [Theory]
    [InlineData("FAILED: FileNotFoundException: gone")]
    [InlineData("unknown command: nonsense")]
    [InlineData("busy: wait for the last command")]
    [InlineData("empty command")]
    [InlineData("working: scan")]
    public void AnErrorAnswer_IsAProblem(string text)
    {
        Assert.True(MediaAnswer.Parse(text).Problem);
    }

    [Fact]
    public void ADamagedAnswer_DoesNotThrow()
    {
        Assert.Equal("", MediaAnswer.Parse("").Word);
        Assert.Equal("x", MediaAnswer.Parse("x =1 =").Word);
    }

    [Fact]
    public void TheCheck3_8_IsInTheListOfChecks_AndHasItsOwnTempFolderPrefix()
    {
        Assert.Contains(CheckList.All, check => check.Name == "3.8" && !check.NeedsLogin);
        Assert.Contains(StorageCopy.PrefixOfCheck38, StorageCopy.KnownPrefixes);
        Assert.Equal(CheckList.All.Select(c => c.Name).Count(), CheckList.All.Select(c => c.Name).Distinct().Count());
    }

    [Fact]
    public void ASetupView_PicksARowByItsKey()
    {
        var view = new SetupView(false, "Backup needs a permission before it can start.",
            [new SetupRowView("photos", false, "Not allowed", "x", "Allow photos and videos", "AskPhotos"), new SetupRowView("location", true, "Allowed", "", null, null)]);

        Assert.Equal("Not allowed", view.Row("photos").State);
        Assert.Contains("location: Allowed", view.ToString());
    }

    [Fact]
    public void TheWebViewVersion_IsReadFromTheAndroidAnswer()
    {
        const string answer = "Current WebView Update Service state\n  Current WebView package (name, version): (com.google.android.webview, 74.0.3729.185)\n";

        Assert.Equal(74, PhoneBackupAccessCheck.WebViewMajorFrom(answer));
        Assert.Null(PhoneBackupAccessCheck.WebViewMajorFrom("nothing useful"));
    }

    [Theory]
    [InlineData(74, false)]
    [InlineData(89, false)]
    [InlineData(133, true)]
    [InlineData(139, true)]
    public void AnOldWebView_CannotRunThePage(int major, bool canRun) =>
        Assert.Equal(canRun, PhoneBackupAccessCheck.PageCanRunWith(major));

    [Fact]
    public void AWebViewThatCannotBeRead_IsTreatedAsFine() =>
        Assert.True(PhoneBackupAccessCheck.PageCanRunWith(null));
}
