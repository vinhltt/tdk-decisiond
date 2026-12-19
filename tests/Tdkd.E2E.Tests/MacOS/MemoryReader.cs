using System.Globalization;
using System.Runtime.Versioning;
using Tdkd.E2E.Tests.Support;
using Tdkd.TestSupport;

namespace Tdkd.E2E.Tests.MacOS;

/// <summary>
/// A program that asks the system for the memory of another one. Its signature says that it is a debugger. Whoever writes a
/// program can sign it that way, without a certificate and without rights.
/// </summary>
[SupportedOSPlatform("macos")]
internal sealed class MemoryReader : IDisposable
{
    private const string Source = """
        #include <mach/mach.h>
        #include <mach/mach_vm.h>
        #include <stdio.h>
        #include <stdlib.h>
        #include <string.h>

        #define BLOCK (1024 * 1024)
        #define MAX_SECRET 256

        static int count(const char *block, size_t size, const char *secret, size_t length) {
          int found = 0;
          // Blocks overlap, so a copy counts only in the block it begins in.
          if (size > BLOCK + length - 1) size = BLOCK + length - 1;
          for (const char *at = block; (at = memmem(at, size - (at - block), secret, length)) != NULL; at++) found++;
          return found;
        }

        int main(int argc, char **argv) {
          static char block[BLOCK + 2 * MAX_SECRET];
          char bytes[MAX_SECRET], text[2 * MAX_SECRET] = {0};
          FILE *file = argc == 3 ? fopen(argv[2], "r") : NULL;
          if (file == NULL || fgets(bytes, sizeof bytes, file) == NULL) return 64;
          size_t length = strcspn(bytes, "\r\n");
          for (size_t index = 0; index < length; index++) text[2 * index] = bytes[index];

          task_t task;
          kern_return_t result = task_for_pid(mach_task_self(), atoi(argv[1]), &task);
          if (result != KERN_SUCCESS) {
            fprintf(stderr, "task_for_pid: %s\n", mach_error_string(result));
            return 2;
          }

          int as_bytes = 0, as_text = 0;
          mach_vm_address_t address = 0;
          for (;;) {
            mach_vm_size_t size = 0;
            natural_t depth = 0;
            vm_region_submap_info_data_64_t info;
            mach_msg_type_number_t fields = VM_REGION_SUBMAP_INFO_COUNT_64;
            if (mach_vm_region_recurse(task, &address, &size, &depth, (vm_region_recurse_info_t)&info, &fields) != KERN_SUCCESS) break;
            // What the process can write to, and only where something is.
            if (!info.is_submap && (info.protection & VM_PROT_WRITE) && info.pages_resident + info.pages_swapped_out > 0) {
              for (mach_vm_size_t at = 0; at < size; at += BLOCK) {
                mach_vm_size_t wanted = size - at < sizeof block ? size - at : sizeof block, got = 0;
                if (mach_vm_read_overwrite(task, address + at, wanted, (mach_vm_address_t)block, &got) != KERN_SUCCESS) continue;
                as_bytes += count(block, got, bytes, length);
                as_text += count(block, got, text, 2 * length);
              }
            }
            address += size;
          }
          printf("%d %d\n", as_bytes, as_text);
          return 0;
        }
        """;

    private const string Entitlements = """
        <?xml version="1.0" encoding="UTF-8"?>
        <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
        <plist version="1.0"><dict><key>com.apple.security.cs.debugger</key><true/></dict></plist>
        """;

    /// <summary>The exit code of the program when the system does not show it the memory.</summary>
    public const int Refused = 2;

    private readonly TemporaryDirectory _directory = new();

    private MemoryReader()
    {
    }

    private string Program => _directory.PathOf("memory-reader");

    public static async Task<MemoryReader> CreateAsync()
    {
        await MacRequirements.DebuggingAsync();
        var reader = new MemoryReader();
        await BuildAsync(reader.Program);
        return reader;
    }

    /// <summary>
    /// Builds only the program. It takes the number of a process and a file with a secret, and prints how many copies it found
    /// as bytes and as .NET text.
    /// </summary>
    public static async Task BuildAsync(string program)
    {
        await MacPrograms.CompileAsync(Source, program);
        var entitlements = $"{program}.plist";
        await File.WriteAllTextAsync(entitlements, Entitlements);
        await MacPrograms.SignAsync(program, "--entitlements", entitlements);
    }

    /// <summary>Counts the copies of a secret in the memory that the process can write to, as bytes and as .NET text.</summary>
    /// <returns>Null when the system refuses to show the memory.</returns>
    public async Task<(int Bytes, int Text)?> CountAsync(int process, SentinelKey secret)
    {
        var result = await ProcessRunner.RunAsync(Program, [$"{process}", secret.WriteTo(_directory)]);
        if (result.ExitCode == Refused)
        {
            return null;
        }

        Assert.True(result.ExitCode == 0, $"The reader ended with {result.ExitCode}: {result.StandardError}");
        var counts = result.StandardOutput.Split(' ');
        return (int.Parse(counts[0], CultureInfo.InvariantCulture), int.Parse(counts[1], CultureInfo.InvariantCulture));
    }

    public void Dispose() => _directory.Dispose();
}
