namespace Tdkd.Vault.Tests;

internal static class VaultAssert
{
    public static VaultException Fails(VaultError expected, Action action)
    {
        var exception = Assert.Throws<VaultException>(action);
        Assert.Equal(expected, exception.Error);
        return exception;
    }
}
