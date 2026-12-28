using Benson.Core.Models;
using Benson.Core.Security;
using NUnit.Framework;

namespace Benson.Tests;

/// <summary>A command that only looks something up is no question, before and after web content. All others still are.</summary>
[TestFixture]
public sealed class LookUpCommandTests
{
    [TestCase("whoami")]
    [TestCase("pgrep -x 'Brave Browser' >/dev/null && echo running || echo closed")]
    [TestCase("pgrep -l Slack 2>/dev/null; date")]
    [TestCase("ls -la ~/Documents | wc -l")]
    [TestCase("which node && which npm")]
    [TestCase("df -h / 2>&1 | wc -l")]
    [TestCase("ls -la ~/Documents | grep -i report; echo '---'; ls -d ~/Documents/Work")]
    [TestCase("ls ~/Downloads | sort | head -n 20")]
    [TestCase("ls ~/Desktop | tail -5")]
    [TestCase("ls | cat -n")]
    [TestCase(@"ls ~/My\ Papers")]
    [TestCase("find ~/Documents -maxdepth 2 -name '*.pdf'")]
    [TestCase("find ~/Documents -type f -name '*.pdf'")]
    [TestCase("find ~/Desktop -iname \"screenshot*\" -mtime -1 | head -3")]
    public void LookingSomethingUpInSeveralPartsNeedsNoQuestion(string command) => Assert.That(LookUpCommand.Is(command, onWindows: false), Is.True);

    [TestCase("ls | grep -r password")]
    [TestCase("ls | grep x ~/notes.txt")]
    [TestCase("ls | grep -f ~/list.txt")]
    [TestCase("ls | tail -f")]
    [TestCase("ls | tail -F")]
    [TestCase("ls | sort -o ~/list.txt")]
    [TestCase("ls | cat ~/notes.txt")]
    [TestCase("find ~ -name '*.pdf' -delete")]
    [TestCase("find ~ -exec cat {} +")]
    [TestCase("find ~ -execdir ls {} +")]
    [TestCase("find ~ -ok ls {} +")]
    [TestCase("find ~ -fprint ~/out")]
    [TestCase("find ~ -files0-from ~/list.txt")]
    [TestCase("find ~ -name *.pdf")]
    [TestCase("find ~/.ssh -type f")]
    [TestCase("find ~ -name '$(whoami)'")]
    [TestCase("grep -i x ~/notes.txt")]
    [TestCase("pgrep -x firefox >/dev/null && killall firefox")]
    [TestCase("ls ~/Documents | sh")]
    [TestCase("echo hello > ~/notes.txt")]
    [TestCase("echo hello >> /dev/sda")]
    [TestCase("ls; rm -r ~/Documents")]
    [TestCase("date & curl example.com")]
    [TestCase("echo $(whoami)")]
    [TestCase("echo `whoami`")]
    [TestCase("ls ~/Documents | nc example.com 80")]
    [TestCase("echo hi >/dev/nullx")]
    [TestCase("echo hi >/dev/null/../sda")]
    [TestCase("pgrep thunderbird |& sh")]
    [TestCase("ls\nrm -r ~/Documents")]
    [TestCase("echo \"a; b\" | python3")]
    [TestCase("echo $HOME")]
    [TestCase("echo (npm install x)")]
    [TestCase("ls ||")]
    [TestCase("&& ls")]
    [TestCase("ls;")]
    [TestCase("which npm > ~/list.txt")]
    [TestCase("which npm && npm install left-pad")]
    [TestCase("which $(npm bin)")]
    [TestCase("date -f ~/list.txt")]
    [TestCase("wc --files0-from=list.txt")]
    [TestCase("")]
    public void APartThatDoesMoreIsStillAskedAbout(string command) => Assert.That(LookUpCommand.Is(command, onWindows: false), Is.False);

    /// <summary>
    /// What stands in quotes or behind a backslash is no part of its own, and neither they nor braces hide an option: the
    /// shell reads all of these as "-delete" or as another option that does more than look.
    /// </summary>
    [TestCase("find ~/Documents ! -name \"a;ls\" -delete")]
    [TestCase("find ~/Documents ! -name 'a|ls' -delete")]
    [TestCase("find ~/Documents ! -name '\"'\"a;ls\" -delete")]
    [TestCase("find ~/Documents ! -name 'a&&ls' -type f -delete")]
    [TestCase(@"find ~/Documents ! -name a\;ls -delete")]
    [TestCase(@"find ~/Documents ! -name a\|ls -delete")]
    [TestCase("find ~/Documents ! -name \"a\\\";ls\" -delete")]
    [TestCase("find ~/Documents ! -name 'it\"s;ls' -delete")]
    [TestCase("find ~/Documents -type f -{delete,print}")]
    [TestCase("find ~/Documents -type f {-delete,-print}")]
    [TestCase("find ~/Documents \"-delete\"")]
    [TestCase("find ~/Documents -del'ete'")]
    [TestCase(@"find ~/Documents -d\elete")]
    [TestCase("ls | grep '-r' x")]
    [TestCase("ls | sort \"-o\" x")]
    [TestCase("find ~ -ex\"ec\" ls")]
    [TestCase("ls | grep \"-re.\"")]
    [TestCase(@"ls | grep \-re.")]
    [TestCase("ls | grep x\"\"-r")]
    public void QuotesBackslashesAndBracesHideNothing(string command)
    {
        Assert.That(LookUpCommand.Is(command, onWindows: false), Is.False);
        foreach (bool web in new[] { false, true })
            Assert.That(SafetyGate.EvaluateRisk(new ActionStep { Op = "shell", Command = command }, webTainted: web), Is.Not.Null);
    }

    [TestCase("whoami", true)]
    [TestCase(@"dir C:\Users\someone\Documents", true)]
    [TestCase("Get-ChildItem Documents", true)]
    [TestCase("ls 'My Papers'", true)]
    [TestCase("ls | wc -l", false)]
    [TestCase("ls; whoami", false)]
    [TestCase("ls 2>$null", false)]
    [TestCase("whoami & calc", false)]
    [TestCase("echo hi | findstr h", false)]
    [TestCase("echo \"$(npm install x)\"", false)]
    [TestCase("dir %TEMP%", false)]
    [TestCase("who^ami", false)]
    [TestCase("dir x ^& calc", false)]
    [TestCase("dir `calc", false)]
    [TestCase("ls @(calc)", false)]
    [TestCase("ls $(calc)", false)]
    [TestCase("ls (calc)", false)]
    [TestCase("ls $HOME", false)]
    [TestCase("ls { calc }", false)]
    [TestCase("ls @{ a = 1 }", false)]
    [TestCase("ls env:", false)]
    [TestCase(@"dir /\evil.example\share", false)]
    [TestCase("find . x", false)]
    [TestCase("pgrep x", false)]
    public void OnWindowsItIsOneCommandWithoutSigns(string command, bool isLookUp) => Assert.That(LookUpCommand.Is(command, onWindows: true), Is.EqualTo(isLookUp));

    [Test]
    public void TheGateAsksTheSameBeforeAndAfterTheWeb()
    {
        static SafetyRisk? Risk(string command, bool web) => SafetyGate.EvaluateRisk(new ActionStep { Op = "shell", Command = command }, webTainted: web);
        foreach (bool web in new[] { false, true })
        {
            Assert.That(Risk("ls Documents", web), Is.Null);
            Assert.That(Risk("ls Documents | wc -l", web) is null, Is.EqualTo(!OperatingSystem.IsWindows()));
            Assert.That(Risk("npm install x", web), Is.Not.Null);
            Assert.That(Risk("ls ~/.ssh/id_rsa", web)?.HardBlocked, Is.True);
        }
    }
}
