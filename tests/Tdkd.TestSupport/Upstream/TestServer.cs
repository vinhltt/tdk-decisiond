using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;

namespace Tdkd.TestSupport.Upstream;

public static class TestServer
{
    /// <summary>
    /// A web server that reads no settings. The usual builders watch a settings file, and on Linux every server then takes one of
    /// the few inotify instances that all programs of a user share, often 128.
    /// </summary>
    public static WebApplicationBuilder CreateBuilder()
    {
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        builder.WebHost.UseKestrelCore();
        return builder;
    }
}
