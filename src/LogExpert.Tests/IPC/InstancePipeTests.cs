using System.Collections.Concurrent;
using System.Security.AccessControl;
using System.Security.Principal;

using LogExpert.Classes;
using LogExpert.Core.Classes.IPC;
using LogExpert.Core.Interfaces;

using Moq;

using NUnit.Framework;

namespace LogExpert.Tests.IPC;

[TestFixture]
internal sealed class InstancePipeTests
{
    // Windows session ids are never negative, so a running LogExpert is not disturbed.
    private static readonly int _firstSession = -2 * Environment.ProcessId;
    private static readonly int _secondSession = _firstSession - 1;

    [Test]
    public async Task SendCommand_InstancesInTwoSessions_ReachesTheInstanceOfItsOwnSession ()
    {
        using CancellationTokenSource cts = new();
        BlockingCollection<string> first = [];
        BlockingCollection<string> second = [];
        var servers = new[] { StartServer(_firstSession, first, cts.Token), StartServer(_secondSession, second, cts.Token) };

        Program.SendCommandToServer(_firstSession, Program.SerializeCommandIntoNonFormattedJSON(["first.log"], true));
        Program.SendCommandToServer(_secondSession, Program.SerializeCommandIntoNonFormattedJSON(["second.log"], true));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(TakeFile(first), Is.EqualTo("first.log"));
            Assert.That(TakeFile(second), Is.EqualTo("second.log"));
        }

        await cts.CancelAsync().ConfigureAwait(false);
        await Task.WhenAll(servers).ConfigureAwait(false);
    }

    [Test]
    public void CreateInstanceMutex_OnlyAnOlderVersionIsRunning_IsTheFirstInstance ()
    {
        // Versions up to 1.50 listen on another pipe, so they cannot receive files from this version.
        using Mutex olderVersion = new(false, $"Local\\LogExpertInstanceMutex{_firstSession}");

        using var mutex = Program.CreateInstanceMutex(_firstSession);

        Assert.That(mutex, Is.Not.Null);
    }

    [Test]
    public void CreateInstanceMutex_FirstInstanceHasClosed_IsTheFirstInstance ()
    {
        using (Program.CreateInstanceMutex(_firstSession))
        {
            Assert.That(Program.CreateInstanceMutex(_firstSession), Is.Null);
        }

        using var mutex = Program.CreateInstanceMutex(_firstSession);

        Assert.That(mutex, Is.Not.Null);
    }

    [Test]
    public void SendCommand_NoInstanceAnswers_ReportsTheFailure ()
    {
        var command = Program.SerializeCommandIntoNonFormattedJSON(["application.log"], true);

        Assert.That(() => Program.SendCommandToServer(_firstSession, command, 100), Throws.TypeOf<TimeoutException>());
    }

    [Test]
    public void CreateInstanceMutex_FirstInstanceRunsAsAdministrator_IsNotTheFirstInstance ()
    {
        using var administrator = Program.CreateInstanceMutex(_firstSession)!;
        MutexSecurity readOnly = new();
        readOnly.AddAccessRule(new MutexAccessRule(WindowsIdentity.GetCurrent().User!, MutexRights.Synchronize, AccessControlType.Allow));
        administrator.SetAccessControl(readOnly);

        Assert.That(Program.CreateInstanceMutex(_firstSession), Is.Null);
    }

    private static Task StartServer (int sessionId, BlockingCollection<string> receivedFiles, CancellationToken token)
    {
        LogExpertProxy proxy = new(new Mock<ILogTabWindow>().Object);
        return Program.RunServerLoopAsync(
            sessionId,
            (message, _) => receivedFiles.Add(message.Payload.ToObject<LoadPayload>()!.Files[0]),
            proxy,
            token);
    }

    private static string? TakeFile (BlockingCollection<string> receivedFiles)
    {
        return receivedFiles.TryTake(out var file, TimeSpan.FromSeconds(5)) ? file : null;
    }
}