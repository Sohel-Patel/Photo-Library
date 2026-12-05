using PhotoLibrary.Server.Uploads;

namespace PhotoLibrary.Server.Tests.Uploads;

public class UploadFileIdTests
{
    [Fact]
    public void New_id_belongs_to_its_owner()
    {
        var ownerId = Guid.NewGuid();

        var id = UploadFileId.Create(ownerId);

        Assert.True(UploadFileId.TryGetOwner(id, out var foundOwner));
        Assert.Equal(ownerId, foundOwner);
    }

    [Fact]
    public void Two_uploads_get_different_ids()
    {
        var ownerId = Guid.NewGuid();

        Assert.NotEqual(UploadFileId.Create(ownerId), UploadFileId.Create(ownerId));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("../../library/photo.jpg")]
    [InlineData("0123456789abcdef0123456789abcdef_0123456789abcdef0123456789abcdef")] // wrong separator
    [InlineData("0123456789ABCDEF0123456789ABCDEF-0123456789abcdef0123456789abcdef")] // upper case
    [InlineData("0123456789abcdef0123456789abcdef-0123456789abcdef0123456789abcde")]  // one character short
    [InlineData("0123456789abcdef0123456789abcdef-0123456789abcdef012345678/../ab")] // path characters
    public void Id_with_wrong_form_is_not_valid(string? id)
    {
        Assert.False(UploadFileId.IsValid(id));
        Assert.False(UploadFileId.TryGetOwner(id, out _));
    }
}
