using System.Runtime.Versioning;
using Tdkd.TestSupport;

namespace Tdkd.E2E.Tests.Install;

/// <summary>
/// The cases of tests/shared/write-access-cases.tsv, which the unit tests of WriteAccess judge as well, and the entries of
/// tests/shared/mac-access-list-cases.tsv, judged here by the check for macOS with a stand-in for its ls.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class InstallTableTests : IDisposable
{
    private const string Debian = "docker.io/library/debian:12";

    private const string AptInstall =
        "{ apt-get update -qq && apt-get install -y -qq --no-install-recommends curl openssl ca-certificates acl; } >/dev/null 2>&1";

    private const string Runner = """
set -u
if [ "${WITHOUT_GETFACL:-}" = 1 ]; then mv /usr/bin/getfacl /usr/bin/getfacl.off; fi
cp /script/install.sh /tmp/install.sh
chmod 644 /tmp/install.sh
mkdir -p /work
chmod 755 /work
tab="$(printf '\t')"
while IFS="$tab" read -r id user passwd group owner gid mode acl verdict; do
  case "$id" in '' | '#'*) continue ;; esac
  uid="${user%%:*}"
  ugid="${user##*:}"
  for pair in "passwd:$passwd" "group:$group"; do
    file="/etc/${pair%%:*}"
    content="${pair#*:}"
    case "$content" in
      -) : >"$file" ;;
      UNREADABLE) printf 'x:x:99999:99999::/:/bin/sh\n' >"$file" ;;
      *) printf '%s\n' "$content" | tr ';' '\n' >"$file" ;;
    esac
    if [ "$content" = UNREADABLE ]; then chmod 000 "$file"; else chmod 644 "$file"; fi
  done
  rm -rf /work/h
  mkdir -p /work/h/.local/bin
  chown "$uid:$ugid" /work/h /work/h/.local
  chmod 755 /work/h /work/h/.local
  chown "$owner:$gid" /work/h/.local/bin
  chmod "$mode" /work/h/.local/bin
  if [ "$acl" != - ]; then setfacl -m "$acl" /work/h/.local/bin || echo "SETFACL-FAILED $id"; fi
  output="$(setpriv --reuid "$uid" --regid "$ugid" --clear-groups env HOME=/work/h TDKD_INSTALL_BASE_URL=http://127.0.0.1:9 PATH=/usr/bin:/bin sh /tmp/install.sh 2>&1)"
  case "$output" in
    *"could not ask"*) result=accept ;;
    *) result=refuse ;;
  esac
  echo "RESULT $id $result"
  [ "$result" = "$verdict" ] || echo "DETAIL $id: $(printf '%s' "$output" | head -n 2 | tr '\n' ' ')"
done </script/cases.tsv
""";

    private readonly TemporaryDirectory _directory = new();

    public static TheoryData<string> MacCases => [.. MacRows().Select(row => row[0])];

    public void Dispose() => _directory.Dispose();

    /// <summary>All rows in one container, because each has to see its own passwd and group files and its own folder.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Every_case_of_the_table_is_judged_as_the_table_says(bool withoutGetfacl)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The script of Windows is another one");
        InstallSmoke.RequireContainers();
        await File.WriteAllTextAsync(_directory.PathOf("install.sh"), InstallScript.Released.Text, TestContext.Current.CancellationToken);
        File.Copy(RepositoryRoot.PathOf("tests", "shared", "write-access-cases.tsv"), _directory.PathOf("cases.tsv"));
        await File.WriteAllTextAsync(_directory.PathOf("run.sh"), Runner, TestContext.Current.CancellationToken);

        var result = await ProcessRunner.RunAsync(
            "podman",
            ["run", "--rm", "--network", "host", "--env", $"WITHOUT_GETFACL={(withoutGetfacl ? 1 : 0)}", "--volume", $"{_directory.Root}:/script:ro", Debian, "sh", "-c", $"{AptInstall} && sh /script/run.sh"],
            new ProcessOptions { Timeout = TimeSpan.FromMinutes(10), KeepsLoginSession = true });

        var lines = result.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var results = lines.Where(line => line.StartsWith("RESULT ", StringComparison.Ordinal)).Select(line => line.Split(' ')).ToDictionary(parts => parts[1], parts => parts[2]);
        // Without getfacl a list cannot be read, so every folder that has one is refused; the other rows are judged by their mode.
        var wrong = Rows().Where(row => !results.TryGetValue(row[0], out var got) || got != (withoutGetfacl && row[7] != "-" ? "refuse" : row[8])).Select(row => row[0]).ToList();

        Assert.True(wrong.Count == 0 && results.Count == Rows().Length, $"Not as the table says: {string.Join(", ", wrong)}\n{string.Join('\n', lines.Where(line => !line.StartsWith("RESULT ", StringComparison.Ordinal)))}\n{result.StandardError}");
    }

    /// <summary>Whoever does not own the folder cannot run chmod on it, so the message says who has to.</summary>
    [Fact]
    public async Task The_advice_names_who_has_to_take_the_access_away()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The script of Windows is another one");
        InstallSmoke.RequireContainers();
        await File.WriteAllTextAsync(_directory.PathOf("install.sh"), InstallScript.Released.Text, TestContext.Current.CancellationToken);
        const string run = "setpriv --reuid 1000 --regid 1000 --clear-groups env HOME=/work/h TDKD_INSTALL_BASE_URL=http://127.0.0.1:9 PATH=/usr/bin:/bin sh /tmp/install.sh";

        var result = await ProcessRunner.RunAsync(
            "podman",
            [
                "run", "--rm", "--network", "host", "--volume", $"{_directory.Root}:/script:ro", Debian, "sh", "-c",
                $"{AptInstall} && cp /script/install.sh /tmp/install.sh && chmod 644 /tmp/install.sh && mkdir -p /work/h/.local/bin && "
                + "chmod 755 /work && chown 1000:1000 /work/h /work/h/.local && chmod 755 /work/h /work/h/.local && "
                + $"chown 0:0 /work/h/.local/bin && chmod 775 /work/h/.local/bin && {{ {run}; echo === >&2; "
                + $"chown 1000:0 /work/h/.local/bin; {run}; }}",
            ],
            new ProcessOptions { Timeout = TimeSpan.FromMinutes(8), KeepsLoginSession = true });

        var parts = result.StandardError.Split("===");
        Assert.Contains("Ask the owner of the folder, or root, to run: chmod go-w /work/h/.local/bin", parts[0]);
        Assert.Contains("Run: chmod go-w /work/h/.local/bin", parts[1]);
        Assert.DoesNotContain("Ask the owner", parts[1]);
    }

    [Theory]
    [MemberData(nameof(MacCases))]
    public async Task Each_entry_for_macOS_is_judged_as_the_table_says(string id)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The script of Windows is another one");
        var row = MacRows().Single(candidate => candidate[0] == id);
        using var user = new InstallUser();
        var me = (await ProcessRunner.RunAsync("id", ["-un"])).StandardOutput.Trim();

        // This machine is made to look like macOS: uname says Darwin, and the ls of the system names one entry for the folder.
        var tools = Directory.CreateDirectory(user.PathOf("tools")).FullName;
        foreach (var tool in new[] { "sh", "curl", "openssl", "grep", "sed", "mktemp", "mkdir", "cp", "mv", "rm", "chmod", "find", "id", "awk", "ls", "dirname", "readlink" })
        {
            File.CreateSymbolicLink(Path.Combine(tools, tool), InstallScript.FindProgram(tool)!);
        }

        WriteProgram(Path.Combine(tools, "uname"), "case \"$1\" in -s) echo Darwin ;; *) echo x86_64 ;; esac\n");
        var list = Path.Combine(Directory.CreateDirectory(user.PathOf("stub")).FullName, "ls");
        var name = row[1] == "user" && row[2] == "me" ? me : row[2];
        var permissions = row[5] == "-" ? row[6] : $"{row[6]},{row[5]}";
        WriteProgram(list, $"case \"$2\" in */.local/bin) echo \"drwxr-xr-x+ 2 u g 64 d $2\"; echo ' 0: {row[1]}:{name} {row[4]} {permissions}' ;; *) echo \"drwxr-xr-x 2 u g 64 d $2\" ;; esac\n");
        Directory.CreateDirectory(user.InstallFolder);

        // No group is private on macOS, so the folders above must not be writable by a group, as they are not there.
        foreach (var folder in new[] { Path.GetDirectoryName(user.Home)!, user.Home, Path.GetDirectoryName(user.InstallFolder)!, user.InstallFolder })
        {
            File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }

        var result = await InstallScript.Released.Replacing("/bin/ls -led", $"{list} -led")
            .RunAsync(user, "http://127.0.0.1:9", "sh", [], path: tools);

        var refused = result.StandardError.Contains("access control list", StringComparison.Ordinal);
        Assert.Equal(row[7] == "true", refused);
        if (!refused)
        {
            Assert.Contains("could not ask", result.StandardError);
        }
    }

    private static string[][] Rows() => Table("write-access-cases.tsv");

    private static string[][] MacRows() => Table("mac-access-list-cases.tsv");

    private static string[][] Table(string name) => [.. File.ReadAllLines(RepositoryRoot.PathOf("tests", "shared", name))
        .Where(line => line.Length > 0 && line[0] != '#')
        .Select(line => line.Split('\t'))];

    private static void WriteProgram(string file, string commands)
    {
        File.WriteAllText(file, "#!/bin/sh\n" + commands);
        File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }
}
