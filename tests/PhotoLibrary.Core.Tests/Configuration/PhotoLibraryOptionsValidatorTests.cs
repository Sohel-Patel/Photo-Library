using PhotoLibrary.Core.Configuration;

namespace PhotoLibrary.Core.Tests.Configuration;

public class PhotoLibraryOptionsValidatorTests
{
    private static readonly PhotoLibraryOptionsValidator Validator = new();

    private static PhotoLibraryOptions ValidOptions() => new()
    {
        StorageRoot = Path.GetTempPath(), // always an absolute path, on every OS
        Port = 5080,
        MaxStorageGb = 290,
        MinFreeSpaceGb = 5,
        MaxHashesPerCheck = 500,
        AssetPageSize = 200,
        MaxAssetsPerChange = 1000,
        MaxUploadSizeMb = 4096,
        UploadExpirationHours = 168,
        UploadCleanupIntervalMinutes = 60,
        ThumbnailSmallPx = 400,
        ThumbnailPreviewPx = 1920,
        ThumbnailQuality = 80,
        ThumbnailMemoryLimitMb = 512,
        ThumbnailWorkers = 2,
        ThumbnailBatchSize = 50,
        ThumbnailCheckIntervalMinutes = 10,
        TrashDays = 30,
        TrashPurgeIntervalMinutes = 60,
        DatabaseCopyIntervalHours = 24,
        DatabaseDailyCopiesToKeep = 7,
        VideoFrameTimeoutSeconds = 30,
        ShutdownTimeoutSeconds = 15,
        LibraryRecheckSeconds = 30,
    };

    [Fact]
    public void Valid_options_pass()
    {
        var result = Validator.Validate(null, ValidOptions());

        Assert.True(result.Succeeded);
    }

    [Fact]
    public void No_storage_limit_is_allowed()
    {
        var options = ValidOptions();
        options.MaxStorageGb = null;

        Assert.True(Validator.Validate(null, options).Succeeded);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void MissingStorageRoot_IsAllowed_ForSetupMode(string storageRoot)
    {
        // No storage folder yet: the server starts in setup mode and the wizard chooses one.
        var options = ValidOptions();
        options.StorageRoot = storageRoot;

        Assert.True(Validator.Validate(null, options).Succeeded);
    }

    [Fact]
    public void Relative_storage_root_fails()
    {
        var options = ValidOptions();
        options.StorageRoot = "photos";

        var result = Validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains("absolute path", result.FailureMessage);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(65536)]
    public void Port_out_of_range_fails(int port)
    {
        var options = ValidOptions();
        options.Port = port;

        var result = Validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains("Port", result.FailureMessage);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-10)]
    public void Storage_limit_of_zero_or_less_fails(int maxStorageGb)
    {
        var options = ValidOptions();
        options.MaxStorageGb = maxStorageGb;

        var result = Validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains("MaxStorageGb", result.FailureMessage);
    }

    [Fact]
    public void Negative_min_free_space_fails()
    {
        var options = ValidOptions();
        options.MinFreeSpaceGb = -1;

        var result = Validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains("MinFreeSpaceGb", result.FailureMessage);
    }

    [Fact]
    public void MaxHashesPerCheck_of_zero_fails()
    {
        var options = ValidOptions();
        options.MaxHashesPerCheck = 0;

        var result = Validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains("MaxHashesPerCheck", result.FailureMessage);
    }

    [Fact]
    public void AssetPageSize_of_zero_fails()
    {
        var options = ValidOptions();
        options.AssetPageSize = 0;

        var result = Validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains("AssetPageSize", result.FailureMessage);
    }

    [Fact]
    public void MaxUploadSizeMb_of_zero_fails()
    {
        var options = ValidOptions();
        options.MaxUploadSizeMb = 0;

        var result = Validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains("MaxUploadSizeMb", result.FailureMessage);
    }

    [Fact]
    public void UploadExpirationHours_of_zero_fails()
    {
        var options = ValidOptions();
        options.UploadExpirationHours = 0;

        var result = Validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains("UploadExpirationHours", result.FailureMessage);
    }

    [Fact]
    public void UploadCleanupIntervalMinutes_of_zero_fails()
    {
        var options = ValidOptions();
        options.UploadCleanupIntervalMinutes = 0;

        var result = Validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains("UploadCleanupIntervalMinutes", result.FailureMessage);
    }

    [Fact]
    public void ThumbnailSmallPx_of_zero_fails()
    {
        var options = ValidOptions();
        options.ThumbnailSmallPx = 0;

        var result = Validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains("ThumbnailSmallPx", result.FailureMessage);
    }

    [Fact]
    public void Preview_smaller_than_small_thumbnail_fails()
    {
        var options = ValidOptions();
        options.ThumbnailSmallPx = 400;
        options.ThumbnailPreviewPx = 300;

        var result = Validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains("ThumbnailPreviewPx", result.FailureMessage);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(101)]
    public void ThumbnailQuality_outside_1_to_100_fails(int quality)
    {
        var options = ValidOptions();
        options.ThumbnailQuality = quality;

        var result = Validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains("ThumbnailQuality", result.FailureMessage);
    }

    [Fact]
    public void ThumbnailMemoryLimitMb_of_zero_fails()
    {
        var options = ValidOptions();
        options.ThumbnailMemoryLimitMb = 0;

        var result = Validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains("ThumbnailMemoryLimitMb", result.FailureMessage);
    }

    [Fact]
    public void ThumbnailWorkers_of_zero_fails()
    {
        var options = ValidOptions();
        options.ThumbnailWorkers = 0;

        var result = Validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains("ThumbnailWorkers", result.FailureMessage);
    }

    [Fact]
    public void ThumbnailBatchSize_of_zero_fails()
    {
        var options = ValidOptions();
        options.ThumbnailBatchSize = 0;

        var result = Validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains("ThumbnailBatchSize", result.FailureMessage);
    }

    [Fact]
    public void All_problems_are_reported_together()
    {
        var options = new PhotoLibraryOptions
        {
            StorageRoot = "photos", Port = 0, MaxStorageGb = 0, MinFreeSpaceGb = -1, MaxHashesPerCheck = 0,
            AssetPageSize = 0, MaxAssetsPerChange = 0, MaxUploadSizeMb = 0, UploadExpirationHours = 0, UploadCleanupIntervalMinutes = 0,
            ThumbnailSmallPx = 0, ThumbnailPreviewPx = -1, ThumbnailQuality = 0, ThumbnailMemoryLimitMb = 0,
            ThumbnailWorkers = 0, ThumbnailBatchSize = 0, ThumbnailCheckIntervalMinutes = 0,
            TrashDays = 0, TrashPurgeIntervalMinutes = 0, VideoFrameTimeoutSeconds = 0,
        };

        var result = Validator.Validate(null, options);

        Assert.Equal(24, result.Failures!.Count()); // 20 older settings + LibraryRecheckSeconds, the two database copy settings (0 here) and MaxAssetsPerChange
    }

    [Fact]
    public void PairingAddresses_ArePlainServerAddresses_Pass()
    {
        var options = ValidOptions();
        options.PairingAddresses = ["http://192.168.1.20:5080", "https://photos.example.com", "http://127.0.0.1:41000"];

        Assert.True(Validator.Validate(null, options).Succeeded);
    }

    [Theory]
    [InlineData("192.168.1.20:5080")]
    [InlineData("http://user:secret@192.168.1.20")]
    [InlineData("http://192.168.1.20:5080/pair")]
    [InlineData("")]
    public void PairingAddress_ThatIsNotAServerAddress_IsAConfigError(string address)
    {
        var options = ValidOptions();
        options.PairingAddresses = [address];

        var result = Validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains("PairingAddresses", result.FailureMessage);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(10_001)]
    public void MaxAssetsPerChange_OutsideItsLimits_IsAConfigError(int value)
    {
        var options = ValidOptions();
        options.MaxAssetsPerChange = value;

        var result = Validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains("MaxAssetsPerChange", result.FailureMessage);
    }

    [Fact]
    public void TrashDaysBelowOne_IsAConfigError()
    {
        var options = ValidOptions();
        options.TrashDays = 0;

        var result = Validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains("TrashDays", result.FailureMessage);
    }

    [Fact]
    public void TrashPurgeIntervalBelowOne_IsAConfigError()
    {
        var options = ValidOptions();
        options.TrashPurgeIntervalMinutes = 0;

        var result = Validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains("TrashPurgeIntervalMinutes", result.FailureMessage);
    }

    [Fact]
    public void DatabaseCopySettingsBelowOne_AreConfigErrors()
    {
        var options = ValidOptions();
        options.DatabaseCopyIntervalHours = 0;
        options.DatabaseDailyCopiesToKeep = 0; // would delete every daily copy at once

        var result = Validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains("DatabaseCopyIntervalHours", result.FailureMessage);
        Assert.Contains("DatabaseDailyCopiesToKeep", result.FailureMessage);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(121)]
    public void ShutdownTimeout_MustBeBetween1And120Seconds(int seconds)
    {
        var options = ValidOptions();
        options.ShutdownTimeoutSeconds = seconds;

        var result = Validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains("ShutdownTimeoutSeconds", result.FailureMessage);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3601)]
    public void LibraryRecheck_MustBeBetween1And3600Seconds(int seconds)
    {
        var options = ValidOptions();
        options.LibraryRecheckSeconds = seconds;

        var result = Validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains("LibraryRecheckSeconds", result.FailureMessage);
    }

    [Fact]
    public void VideoFrameTimeout_MustBeAtLeastOneSecond()
    {
        var options = ValidOptions();
        options.VideoFrameTimeoutSeconds = 0;

        var result = Validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains("VideoFrameTimeoutSeconds", result.FailureMessage);
    }

    [Fact]
    public void EmptyFfmpegPath_IsAllowed_FfmpegIsOptional()
    {
        var options = ValidOptions();
        options.FfmpegPath = "";

        Assert.True(Validator.Validate(null, options).Succeeded);
    }

    [Fact]
    public void ThumbnailCheckIntervalMinutes_of_zero_fails()
    {
        var options = ValidOptions();
        options.ThumbnailCheckIntervalMinutes = 0;

        var result = Validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains("ThumbnailCheckIntervalMinutes", result.FailureMessage);
    }

    [Theory]
    [InlineData("")]
    [InlineData("0123456789abcdef0123456789abcdef")]
    [InlineData("0123456789ABCDEF0123456789ABCDEF")]
    public void LibraryId_EmptyOr32Hex_IsAllowed(string libraryId)
    {
        var options = ValidOptions();
        options.LibraryId = libraryId;

        Assert.True(Validator.Validate(null, options).Succeeded);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("01234567-89ab-cdef-0123-456789abcdef")]
    [InlineData("0123456789abcdef0123456789abcdeZ")]
    public void LibraryId_ThatIsNot32Hex_Fails(string libraryId)
    {
        var options = ValidOptions();
        options.LibraryId = libraryId;

        var result = Validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains("LibraryId must be empty or 32 hex characters", result.FailureMessage);
    }
}