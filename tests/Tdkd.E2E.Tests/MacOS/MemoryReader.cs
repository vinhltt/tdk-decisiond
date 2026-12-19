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
          for (int pass = 0; pass < 2; pass++) {
          int before_bytes = as_bytes, before_text = as_text;
          long regions = 0, submaps = 0, empty = 0, failed = 0, short_reads = 0, read_mb = 0, resident = 0, swapped = 0;
          mach_vm_address_t address = 0;
          for (;;) {
            mach_vm_size_t size = 0;
            natural_t depth = 0;
            vm_region_submap_info_data_64_t info;
            mach_msg_type_number_t fields = VM_REGION_SUBMAP_INFO_COUNT_64;
            if (mach_vm_region_recurse(task, &address, &size, &depth, (vm_region_recurse_info_t)&info, &fields) != KERN_SUCCESS) break;
            // What the process can write to, and only where something is.
            if (info.is_submap) submaps++;
            if (!info.is_submap && (info.protection & VM_PROT_WRITE)) {
              regions++; resident += info.pages_resident; swapped += info.pages_swapped_out;
              if (info.pages_resident + info.pages_swapped_out == 0) {
                empty++;
                if (pass == 1) fprintf(stderr, "empty %llx %llu KB tag %u share %u\n", address, size >> 10, info.user_tag, info.share_mode);
              }
            }
            if (!info.is_submap && (info.protection & VM_PROT_WRITE) && (pass == 1 || info.pages_resident + info.pages_swapped_out > 0)) {
              int region_before = as_bytes + as_text;
              for (mach_vm_size_t at = 0; at < size; at += BLOCK) {
                mach_vm_size_t wanted = size - at < sizeof block ? size - at : sizeof block, got = 0;
                if (mach_vm_read_overwrite(task, address + at, wanted, (mach_vm_address_t)block, &got) != KERN_SUCCESS) { failed++; continue; }
                if (got != wanted) short_reads++;
                read_mb += got >> 10;
                as_bytes += count(block, got, bytes, length);
                as_text += count(block, got, text, 2 * length);
              }
              if (as_bytes + as_text != region_before) fprintf(stderr, "found in %llx %llu KB tag %u resident %u swapped %u prot %d\n", address, size >> 10, info.user_tag, info.pages_resident, info.pages_swapped_out, info.protection);
            }
            address += size;
          }
          fprintf(stderr, "pass %d: %d %d; end %llx regions %ld submaps %ld empty %ld failed %ld short %ld read %ld KB resident %ld swapped %ld\n", pass, as_bytes - before_bytes, as_text - before_text, address, regions, submaps, empty, failed, short_reads, read_mb, resident, swapped);
          if (pass == 0) printf("%d %d\n", as_bytes, as_text);
          }
          return 0;
        }
        """;

    private const string Entitlements = """
        <?xml version="1.0" encoding="UTF-8"?>
        <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
        <plist version="1.0"><dict><key>com.apple.security.cs.debugger</key><true/></dict></plist>
        """;

    private readonly TemporaryDirectory _directory = new();

    private MemoryReader()
    {
    }

    private string Program => _directory.PathOf("memory-reader");

    public static async Task<MemoryReader> CreateAsync()
    {
        await MacRequirements.DebuggingAsync();
        var reader = new MemoryReader();
        await MacPrograms.CompileAsync(Source, reader.Program);
        var entitlements = reader._directory.PathOf("entitlements.plist");
        await File.WriteAllTextAsync(entitlements, Entitlements);
        await MacPrograms.SignAsync(reader.Program, "--entitlements", entitlements);
        return reader;
    }

    /// <summary>Counts the copies of a secret in the memory that the process can write to, as bytes and as .NET text.</summary>
    /// <returns>Null when the system refuses to show the memory.</returns>
    public async Task<(int Bytes, int Text)?> CountAsync(int process, SentinelKey secret)
    {
        var result = await ProcessRunner.RunAsync(Program, [$"{process}", secret.WriteTo(_directory)]);
        if (result.ExitCode == 2)
        {
            return null;
        }

        TestContext.Current.TestOutputHelper?.WriteLine($"{DateTime.Now:HH:mm:ss.fff} reader on {process}: {result.StandardOutput}{result.StandardError}");
        Assert.True(result.ExitCode == 0, $"The reader ended with {result.ExitCode}: {result.StandardError}");
        var counts = result.StandardOutput.Split(' ');
        return (int.Parse(counts[0], CultureInfo.InvariantCulture), int.Parse(counts[1], CultureInfo.InvariantCulture));
    }

    public void Dispose() => _directory.Dispose();
}
