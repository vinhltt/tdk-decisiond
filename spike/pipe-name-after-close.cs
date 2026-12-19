#:property AllowUnsafeBlocks=true
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

// What does Windows say about the name of a pipe while one end of its last instance is still open?
const string Name = @"\\.\pipe\sample-name-after-close";

Console.WriteLine("-- server closed, client still open");
var server = Create(first: true, out _);
var client = Open(out _);
server!.Dispose();
Show();
client!.Dispose();
Console.WriteLine("-- then the client closed too");
Show();

Console.WriteLine("-- client closed, server still open");
server = Create(first: true, out _);
client = Open(out _);
client!.Dispose();
Show();
server!.Dispose();

Console.WriteLine("-- two instances: the listening one closed, the connected one with its client open");
server = Create(first: true, out _);
client = Open(out _);
var second = Create(first: false, out _);
second!.Dispose();
Show();
server!.Dispose();
Show();
client!.Dispose();
Show();

// How often does the name look free to a client and taken to a server, while other threads open and close it?
var free = 0;
var refused = 0;
for (var round = 0; round < 3000; round++)
{
    var last = Create(first: true, out var failure);
    if (last is null) { Console.WriteLine($"round {round}: {failure}"); break; }
    var user = Open(out _);
    var closing = Task.Run(() => { last.Dispose(); user?.Dispose(); });
    while (true)
    {
        using var probe = Open(out var error);
        if (probe is null && error == 2) break;
    }
    free++;
    using (var next = Create(first: true, out var taken))
    {
        if (next is null) refused++;
    }
    await closing;
}
Console.WriteLine($"looked free {free} times, could not be claimed {refused} of them");

void Show()
{
    using var opened = Open(out var open);
    using var created = Create(first: true, out var create);
    Console.WriteLine($"open: {(opened is null ? open : 0)}, claim: {(created is null ? create : 0)}");
}

static SafeFileHandle? Open(out int error)
{
    var handle = CreateFileW(Name, 0x3, 0, 0, 3, 0, 0);
    error = Marshal.GetLastPInvokeError();
    if (!handle.IsInvalid) return handle;
    handle.Dispose();
    return null;
}

static SafeFileHandle? Create(bool first, out int error)
{
    var handle = CreateNamedPipeW(Name, 0x3 | (first ? 0x80000u : 0), 0x8, 255, 4096, 4096, 0, 0);
    error = Marshal.GetLastPInvokeError();
    if (!handle.IsInvalid) return handle;
    handle.Dispose();
    return null;
}

[DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)]
static extern SafeFileHandle CreateFileW(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

[DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)]
static extern SafeFileHandle CreateNamedPipeW(string name, uint open, uint mode, uint instances, uint output, uint input, uint timeout, nint security);
