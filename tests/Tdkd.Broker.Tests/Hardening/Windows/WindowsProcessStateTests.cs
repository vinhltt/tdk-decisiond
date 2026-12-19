using Tdkd.Broker.Hardening;
using Tdkd.Broker.Hardening.Windows;

namespace Tdkd.Broker.Tests.Hardening.Windows;

public class WindowsProcessStateTests
{
    private static readonly WindowsProcessState Protected = new(
        IsClosed: true, KeepsThreadsClosed: true, PrefersSystemLibraries: true, ["SystemRoot", "LOCALAPPDATA"]);

    [Fact]
    public void A_protected_process_with_a_clean_environment_passes()
    {
        Protected.Check(startsPrograms: false);
    }

    [Fact]
    public void Every_missing_protection_is_refused()
    {
        WindowsProcessState[] incomplete =
        [
            Protected with { IsClosed = false },
            Protected with { KeepsThreadsClosed = false },
            Protected with { PrefersSystemLibraries = false },
        ];

        Assert.All(incomplete, state =>
            Assert.Throws<UnsafeEnvironmentException>(() => state.Check(startsPrograms: false)));
    }

    [Fact]
    public void Only_a_command_that_starts_programs_may_leave_its_threads_open()
    {
        (Protected with { KeepsThreadsClosed = false }).Check(startsPrograms: true);

        Assert.Throws<UnsafeEnvironmentException>(() => (Protected with { IsClosed = false }).Check(startsPrograms: true));
    }

    [Theory]
    [InlineData("DOTNET_gcServer")]
    [InlineData("HTTPS_PROXY")]
    [InlineData("PATH")]
    [InlineData("SAMPLE_KEY")]
    public void A_variable_that_survived_the_cleanup_is_refused_without_repeating_it(string name)
    {
        var state = Protected with { VariableNames = ["SystemRoot", name] };

        var exception = Assert.Throws<UnsafeEnvironmentException>(() => state.Check(startsPrograms: false));

        Assert.DoesNotContain(name, exception.Message);
    }
}
