using PhotoLibrary.VisualChecks.Checks;

namespace PhotoLibrary.VisualChecks.Tests;

/// <summary>Check 5.3 reads the jobs from Android's own text and from the app's log.</summary>
public sealed class AutomaticBackupCheckTests
{
    [Fact]
    public void ThePlannedJobs_AreReadFromDumpsys()
    {
        const string text = """
            Registered 2 jobs:
              JOB #u0a215/5302: 1a2b3c com.suhel.photos/.BackupJobService
              JOB #u0a215/5301: 4d5e6f com.suhel.photos/.BackupJobService
              JOB #1000/800: 777 android/com.android.server.MountServiceIdler
            """;

        Assert.Equal([5301, 5302], PhoneBackupAccessCheck.PlannedJobs(text));
        Assert.Empty(PhoneBackupAccessCheck.PlannedJobs("Registered 0 jobs:"));
    }

    [Fact]
    public void WhatAJobDid_IsReadFromTheLog_ForThatJobOnly()
    {
        const string log = """
            I/PhotoLibrary( 4321): automatic backup 5301: did not run: ServerOff
            I/PhotoLibrary( 4321): Encrypted connection: on
            I/PhotoLibrary( 4321): automatic backup 5302: ran: Complete
            I/PhotoLibrary( 4321): automatic backup 5301: ran: TimeIsUp
            """;

        Assert.Equal(["did not run: ServerOff", "ran: TimeIsUp"], PhoneBackupAccessCheck.JobOutcomes(log, 5301));
    }
}
