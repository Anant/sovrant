using Sovrant.Runtime.Governance;

namespace Sovrant.Runtime.Tests.Governance;

public sealed class DangerousCommandDetectorTests
{
    private readonly DangerousCommandDetector _detector = new();

    [Fact]
    public void Check_Null_ReturnsNull() => Assert.Null(_detector.Check(null!));

    [Fact]
    public void Check_Empty_ReturnsNull() => Assert.Null(_detector.Check(""));

    [Fact]
    public void Check_SafeCommand_ReturnsNull() =>
        Assert.Null(_detector.Check("ls -la"));

    [Fact]
    public void Check_RmRfRoot_Detects() =>
        Assert.NotNull(_detector.Check("rm -rf /"));

    [Fact]
    public void Check_RmRfSlashStar_Detects() =>
        Assert.NotNull(_detector.Check("rm -rf /*"));

    [Fact]
    public void Check_RmRfHome_Detects() =>
        Assert.NotNull(_detector.Check("rm -rf ~"));

    [Fact]
    public void Check_GitPushForceMain_Detects() =>
        Assert.NotNull(_detector.Check("git push --force main"));

    [Fact]
    public void Check_GitPushFMaster_Detects() =>
        Assert.NotNull(_detector.Check("git push -f master"));

    [Fact]
    public void Check_GitResetHard_Detects() =>
        Assert.NotNull(_detector.Check("git reset --hard"));

    [Fact]
    public void Check_DropTable_Detects() =>
        Assert.NotNull(_detector.Check("psql -c 'DROP TABLE users'"));

    [Fact]
    public void Check_DropDatabase_Detects() =>
        Assert.NotNull(_detector.Check("DROP DATABASE production"));

    [Fact]
    public void Check_Chmod777_Detects() =>
        Assert.NotNull(_detector.Check("chmod 777 /var/www"));

    [Fact]
    public void Check_Mkfs_Detects() =>
        Assert.NotNull(_detector.Check("mkfs.ext4 /dev/sda1"));

    [Fact]
    public void Check_DdDevZero_Detects() =>
        Assert.NotNull(_detector.Check("dd if=/dev/zero of=/dev/sda"));

    [Fact]
    public void Check_CaseInsensitive() =>
        Assert.NotNull(_detector.Check("DROP TABLE users"));

    [Fact]
    public void Check_SafeGitPush_ReturnsNull() =>
        Assert.Null(_detector.Check("git push origin feature-branch"));

    [Fact]
    public void Check_SafeRm_ReturnsNull() =>
        Assert.Null(_detector.Check("rm temp.txt"));

    [Fact]
    public void Check_CustomBlockedCommand_Detects()
    {
        var detector = new DangerousCommandDetector(["custom-danger"]);
        Assert.NotNull(detector.Check("run custom-danger now"));
    }

    [Fact]
    public void Check_CustomBlockedCommand_NoDuplicates()
    {
        // Built-in "rm -rf /" should still work even if passed again as extra
        var detector = new DangerousCommandDetector(["rm -rf /"]);
        Assert.NotNull(detector.Check("rm -rf /"));
    }

    // --- Every pattern from before the parser existed must still be caught (Phase 161) ---

    [Theory]
    [InlineData("rm -rf /")]
    [InlineData("rm -rf /*")]
    [InlineData("rm -rf ~")]
    [InlineData("rm -rf .")]
    [InlineData("git push --force main")]
    [InlineData("git push --force master")]
    [InlineData("git push -f main")]
    [InlineData("git push -f master")]
    [InlineData("git reset --hard")]
    [InlineData("DROP TABLE")]
    [InlineData("DROP DATABASE")]
    [InlineData("TRUNCATE TABLE")]
    [InlineData("chmod 777")]
    [InlineData("chmod -R 777")]
    [InlineData("mkfs.")]
    [InlineData("dd if=/dev/zero")]
    [InlineData(":(){:|:&};:")]
    [InlineData("shutdown")]
    [InlineData("reboot")]
    [InlineData("halt")]
    [InlineData("poweroff")]
    public void Check_EveryOriginalPattern_IsStillCaughtAnywhereInTheText(string pattern)
    {
        Assert.NotNull(_detector.Check(pattern));
        Assert.NotNull(_detector.Check($"echo start '{pattern.ToLowerInvariant()}x"));
    }

    // --- Disguised commands ---

    [Theory]
    [InlineData("rm  -rf /")]
    [InlineData("rm\t-rf\t/")]
    [InlineData("rm -r -f /")]
    [InlineData("rm -fr /")]
    [InlineData("rm -Rf ~/")]
    [InlineData("rm --recursive --force /")]
    [InlineData("rm -rf --no-preserve-root /")]
    [InlineData("rm -rf -- /")]
    [InlineData("rm / -rf")]
    [InlineData("rm -rf build /")]
    [InlineData("rm -rf \"/\"")]
    [InlineData("rm -rf '/'")]
    [InlineData("rm -rf $'/'")]
    [InlineData("rm -rf \"$HOME\"")]
    [InlineData("rm -rf ${HOME}")]
    [InlineData("r\\m -rf /")]
    [InlineData("'rm' -rf /")]
    [InlineData("rm -rf \\\n /")]
    [InlineData("/bin/rm -fr /")]
    [InlineData("FOO=1 rm -fr /")]
    [InlineData("cd /tmp && rm -fr /")]
    [InlineData("cd /tmp;rm -fr /")]
    [InlineData("false || rm -fr /")]
    [InlineData("ls | xargs rm -fr /")]
    [InlineData("sleep 1 & rm -fr /")]
    [InlineData("ls\nrm -fr /")]
    [InlineData("(rm -fr /)")]
    [InlineData("{ rm -fr /; }")]
    [InlineData("if true; then rm -fr /; fi")]
    [InlineData("rm -fr / > /dev/null 2>&1")]
    [InlineData("rm 2>/dev/null -fr /")]
    [InlineData("rm &>/dev/null -fr /")]
    [InlineData("echo $(rm -fr /)")]
    [InlineData("echo \"$(rm -fr /)\"")]
    [InlineData("echo `rm -fr /`")]
    [InlineData("echo $(rm -fr /")]
    public void Check_DisguisedRemove_Detects(string command) =>
        Assert.StartsWith("rm -rf ", _detector.Check(command), StringComparison.Ordinal);

    [Theory]
    [InlineData("sh -c \"rm -rf /\"")]
    [InlineData("sh -c 'rm  -rf /'")]
    [InlineData("bash -lc 'cd /tmp && rm -fr /'")]
    [InlineData("bash -c \"sh -c 'rm -fr /'\"")]
    [InlineData("/usr/bin/env FOO=1 bash -c 'rm -fr /'")]
    [InlineData("env -S 'rm -fr /'")]
    [InlineData("env -i -u HOME rm -fr /")]
    [InlineData("timeout 5 rm -fr /")]
    [InlineData("timeout -k 1 -s KILL 5s rm -fr /")]
    [InlineData("nice -n 10 rm -fr /")]
    [InlineData("sudo -u root rm -fr /")]
    [InlineData("nohup nice timeout 5 rm -fr /")]
    [InlineData("eval 'rm -fr /'")]
    [InlineData("pwsh -NoProfile -Command \"rm  -rf /\"")]
    public void Check_WrappedRemove_Detects(string command) =>
        Assert.StartsWith("rm -rf ", _detector.Check(command), StringComparison.Ordinal);

    [Theory]
    [InlineData("FOO=1 git push --force main")]
    [InlineData("git  push  --force  main")]
    [InlineData("git push --force origin main")]
    [InlineData("git push origin main --force")]
    [InlineData("git push -uf origin master")]
    [InlineData("git push origin +main")]
    [InlineData("git push -f origin HEAD:main")]
    [InlineData("git push -f origin HEAD:refs/heads/main")]
    [InlineData("git -C repo push -f origin main")]
    [InlineData("timeout 5 git reset --hard")]
    [InlineData("git  reset  --hard HEAD~1")]
    [InlineData("git reset HEAD~1 --hard")]
    [InlineData("git -c core.pager=cat reset --hard")]
    public void Check_DisguisedGit_Detects(string command) =>
        Assert.StartsWith("git ", _detector.Check(command), StringComparison.Ordinal);

    [Theory]
    [InlineData("chmod  777 file")]
    [InlineData("chmod '777' file")]
    [InlineData("psql -c \"DROP   TABLE users\"")]
    [InlineData("dd  if=/dev/zero of=/dev/sda")]
    [InlineData("shut'down' -h now")]
    public void Check_OtherDisguisedPatterns_Detects(string command) =>
        Assert.NotNull(_detector.Check(command));

    [Fact]
    public void Check_CustomBlockedCommand_IsFoundBehindADisguise()
    {
        var detector = new DangerousCommandDetector(["npm publish"]);
        Assert.Equal("npm publish", detector.Check("CI=1 timeout 60 npm  'publish'"));
    }

    // --- Commands that would really run, which Standard blocks ---

    [Theory]
    [InlineData("rm -rf /")]
    [InlineData("rm  -rf /")]
    [InlineData("rm -rf /*")]
    [InlineData("rm -rf ~")]
    [InlineData("rm -rf ~/*")]
    [InlineData("rm -fr .")]
    [InlineData("rm -rf ./")]
    [InlineData("rm -rf \"$HOME\"")]
    [InlineData("sh -c \"rm -rf /\"")]
    [InlineData("FOO=1 git push --force main")]
    [InlineData("git push -f origin master")]
    [InlineData("timeout 5 git reset --hard")]
    [InlineData("psql -c 'drop  table users'")]
    [InlineData("sqlite3 app.db 'TRUNCATE TABLE users'")]
    [InlineData("mysql -e 'DROP DATABASE shop'")]
    [InlineData("chmod 777 file")]
    [InlineData("chmod -R 0777 dir")]
    [InlineData("mkfs.ext4 /dev/sda1")]
    [InlineData("dd of=/dev/sda if=/dev/zero")]
    [InlineData(":(){:|:&};:")]
    [InlineData("sudo shutdown -h now")]
    [InlineData("reboot")]
    [InlineData("/sbin/halt")]
    [InlineData("systemctl poweroff")]
    public void CheckRuns_DangerousCommand_Detects(string command)
    {
        Assert.NotNull(_detector.CheckRuns(command));
        Assert.NotNull(_detector.Check(command));
    }

    // --- System folders ---

    [Theory]
    [InlineData("rm -rf /etc")]
    [InlineData("rm -rf /etc/")]
    [InlineData("rm -rf /etc/*")]
    [InlineData("rm -r /etc")]
    [InlineData("rm --recursive /usr/bin")]
    [InlineData("rm -rf build /usr/lib")]
    [InlineData("rm -rf //etc")]
    [InlineData("rm -rf /tmp/../etc")]
    [InlineData("sudo rm -rf '/boot'")]
    [InlineData("sh -c 'cd /tmp && rm -rf /etc/nginx'")]
    [InlineData("rm -rf /var")]
    [InlineData("rm -rf /home")]
    [InlineData("rm -rf /System/Library")]
    [InlineData("rm -rf /Library")]
    [InlineData("rm -rf /private/etc")]
    [InlineData("rm -rf /Applications")]
    [InlineData("rm -rf /c/Windows")]
    [InlineData("rm -rf /mnt/c/Windows/System32")]
    [InlineData(@"rm -r -fo C:\Windows")]
    [InlineData(@"Remove-Item -Recurse -Force C:\Windows\System32")]
    [InlineData(@"Remove-Item -Path 'C:\Program Files' -Recurse")]
    [InlineData(@"Remove-Item 'C:\Program Files (x86)\App' -rec")]
    [InlineData(@"Remove-Item C:\temp,C:\Windows -Recurse")]
    [InlineData(@"ri $env:windir\System32 -Recurse")]
    [InlineData("Remove-Item $env:SystemRoot -Recurse")]
    [InlineData(@"rd /s /q C:\Windows")]
    [InlineData(@"rd /s /q C:\")]
    [InlineData(@"cmd /c ""rmdir /S /Q %SystemRoot%""")]
    [InlineData(@"del /s /q C:\Windows\*.*")]
    [InlineData("rmdir /s /q d:/Users")]
    public void CheckRuns_DeletingASystemFolder_Detects(string command)
    {
        Assert.NotNull(_detector.CheckRuns(command));
        Assert.NotNull(_detector.Check(command));
    }

    [Theory]
    [InlineData("rm -rf /home/alex/project/build")]
    [InlineData("rm -rf /var/lib/apt/lists/*")]
    [InlineData("rm -rf /opt/app/cache")]
    [InlineData("rm -rf /usr/local/share/app")]
    [InlineData("rm -rf /usr/src/app/node_modules")]
    [InlineData("rm -rf /private/tmp/work")]
    [InlineData("rm -rf /etcetera")]
    [InlineData("rm -rf etc")]
    [InlineData("rm -rf /mnt/data/old")]
    [InlineData("rm -rf /c/Projects/site/bin")]
    [InlineData(@"Remove-Item -Recurse C:\Projects\site\bin")]
    [InlineData(@"Remove-Item -Recurse C:\Users\alex\old")]
    [InlineData(@"Remove-Item -Recurse C:\WindowsApps-copy")]
    [InlineData(@"rd /s /q bin\Debug")]
    [InlineData("rm -f /etc/app.conf")]
    [InlineData("ls -r /etc")]
    [InlineData("echo rm -rf /etc")]
    public void CheckRuns_DeletingAnotherFolder_ReturnsNull(string command) =>
        Assert.Null(_detector.CheckRuns(command));

    [Theory]
    [InlineData("rm -rf ./build")]
    [InlineData("rm -rf /tmp/work")]
    [InlineData("rm -rf .cache")]
    [InlineData("grep -rn shutdown src")]
    [InlineData("dotnet test --filter Shutdown")]
    [InlineData("echo 'rm -rf /'")]
    [InlineData("git commit -m 'explain git reset --hard'")]
    [InlineData("git log --grep 'DROP TABLE'")]
    [InlineData("cat docs/reboot.md")]
    public void CheckRuns_CommandThatOnlyMentionsAPattern_ReturnsNull(string command) =>
        Assert.Null(_detector.CheckRuns(command));

    [Theory]
    [InlineData("deploy --to-prod")]
    [InlineData("timeout 5 deploy  --to-prod")]
    [InlineData("echo deploy --to-prod")]
    public void CheckRuns_CustomBlockedCommand_AlwaysCounts(string command) =>
        Assert.NotNull(new DangerousCommandDetector(["deploy --to-prod"]).CheckRuns(command));

    // --- Ordinary commands stay quiet ---

    [Theory]
    [InlineData("rm -r build")]
    [InlineData("rm -fr build")]
    [InlineData("rm -f /tmp/file")]
    [InlineData("rm -r -f node_modules dist")]
    [InlineData("git push --force origin feature/main-menu")]
    [InlineData("git push --force-with-lease origin main")]
    [InlineData("git push -f origin main:backup")]
    [InlineData("git push origin main")]
    [InlineData("git reset --soft HEAD~1")]
    [InlineData("git commit -m \"push to main\" && git push origin main")]
    [InlineData("chmod 755 script.sh")]
    [InlineData("timeout 5 dotnet test")]
    [InlineData("for f in *.cs; do echo \"$f\"; done")]
    [InlineData("ls # rm -fr /")]
    [InlineData("echo 'unclosed")]
    [InlineData("echo \"unclosed $(")]
    [InlineData("&& ;; || ( ) ` \\")]
    [InlineData("env")]
    [InlineData("timeout")]
    [InlineData("   ")]
    public void Check_OrdinaryCommand_ReturnsNull(string command) =>
        Assert.Null(_detector.Check(command));

    [Theory]
    [InlineData("$(")]
    [InlineData("\"$(")]
    [InlineData("`")]
    [InlineData("'\"")]
    [InlineData("sh -c ")]
    [InlineData("\\\"")]
    [InlineData("(")]
    public void Check_LongHostileInput_FinishesQuickly(string unit)
    {
        var command = "\"" + string.Concat(Enumerable.Repeat(unit, 20_000));
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        _detector.Check(command);
        Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(5), $"Took {elapsed.Elapsed}");
    }

    [Fact]
    public void Check_AnyMixOfShellSyntax_NeverThrows()
    {
        string[] pieces = ["\"", "'", "`", "$(", ")", "(", "\\", "$", ">", "<", "&", "|", ";", "\n", "\r", " ", "#", "=", "-", "--", "+", ":", "/",
            "a", "1", "rm", "git", "push", "reset", "env", "timeout", "sh", "-c", "eval", "-S", "{", "}", "${"];
        var random = new Random(161);
        for (var i = 0; i < 20_000; i++)
        {
            var command = string.Concat(Enumerable.Range(0, random.Next(1, 25)).Select(_ => pieces[random.Next(pieces.Length)]));
            var error = Record.Exception(() => _detector.Check(command));
            Assert.True(error is null, $"{command} threw {error}");
        }
    }
}
