using Microsoft.AspNetCore.Http;
using PhotoLibrary.Server.Logging;

namespace PhotoLibrary.Server.Tests.Logging;

/// <summary>The note at the end of an upload request's log line (the offset), used by the Phase 3 gate proof.</summary>
public sealed class UploadLogNoteTests
{
    [Fact]
    public void Patch_NoteHasTheOffsetTheClientWritesAt()
    {
        var context = Request("/api/v1/uploads/abc123");
        context.Request.Headers["Upload-Offset"] = "1048576";

        Assert.Equal(" [Upload-Offset 1048576]", UploadLogNote.For(context));
    }

    [Fact]
    public void Head_NoteHasTheOffsetTheServerAlreadyHas()
    {
        var context = Request("/api/v1/uploads/abc123");
        context.Response.Headers["Upload-Offset"] = "52428800";

        Assert.Equal(" [Upload-Offset 52428800]", UploadLogNote.For(context));
    }

    [Fact]
    public void Post_NoteHasTheAnnouncedSize()
    {
        var context = Request("/api/v1/uploads");
        context.Request.Headers["Upload-Length"] = "3221225472";

        Assert.Equal(" [Upload-Length 3221225472]", UploadLogNote.For(context));
    }

    [Fact]
    public void OtherRequests_GetNoNote()
    {
        var context = Request("/api/v1/assets/check");
        context.Request.Headers["Upload-Offset"] = "5";

        Assert.Equal("", UploadLogNote.For(context));
    }

    [Fact]
    public void ANoteThatIsNotANumber_IsLeftOut()
    {
        var context = Request("/api/v1/uploads/abc123");
        context.Request.Headers["Upload-Offset"] = "5; DROP TABLE";

        Assert.Equal("", UploadLogNote.For(context));
    }

    private static DefaultHttpContext Request(string path)
    {
        var context = new DefaultHttpContext();
        context.Request.Path = path;
        return context;
    }
}
