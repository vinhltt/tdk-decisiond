using System.Runtime.Versioning;
using Tdkd.Broker.Hardening.MacOS;

namespace Tdkd.Broker.Tests.Hardening.MacOS;

/// <summary>
/// Which signatures are strict enough. The names are those that <c>codesign --display --verbose</c> prints for the bits; 0x2 is
/// the mark of a signature without a certificate.
/// </summary>
public class MacProcessTests
{
    [Fact]
    public void A_signature_with_the_hardened_runtime_and_library_validation_is_strict()
    {
        Assert.True(MacProcess.IsStrict(0x12002)); // adhoc,library-validation,runtime
        Assert.True(MacProcess.IsStrict(0x22012003)); // the same with bits that the kernel adds while the program runs
    }

    [Theory]
    [InlineData(0x0, "none")]
    [InlineData(0x20002, "adhoc,linker-signed")]
    [InlineData(0x10002, "adhoc,runtime")]
    [InlineData(0x2002, "adhoc,library-validation")]
    [InlineData(0x12006, "strict, but debuggers are allowed")]
    [InlineData(0x10012002, "strict, but a debugger was there")]
    public void Every_other_signature_is_not(uint flags, string signature)
    {
        Assert.False(MacProcess.IsStrict(flags), signature);
    }

    /// <summary>The program that runs the tests is not the released one.</summary>
    [Fact]
    [SupportedOSPlatform("macos")]
    public void The_kernel_knows_the_signature_of_this_process()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "macOS only");

        Assert.False(MacProcess.HasStrictSignature);
    }
}
