// Tries one way to read a secret out of another process and says how far it got.
//   memread <mode> <pid> <file with the secret>
// Modes: control (task_for_pid), read (task_read_for_pid), attach (ptrace), arguments (KERN_PROCARGS2), set (the task
// list that root can ask the host for).
#include <dlfcn.h>
#include <errno.h>
#include <mach/mach.h>
#include <mach/mach_vm.h>
#include <signal.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/ptrace.h>
#include <sys/sysctl.h>
#include <sys/wait.h>
#include <unistd.h>

static char secret[4096];
static size_t secret_size;

static int holds_secret(const char *bytes, size_t size) { return memmem(bytes, size, secret, secret_size) != NULL; }

static int scan(task_t task) {
  static char block[1024 * 1024];
  mach_vm_address_t address = 0;
  uint64_t regions = 0, total = 0, hits = 0, failures = 0;
  for (;;) {
    mach_vm_size_t size = 0;
    natural_t depth = 0;
    vm_region_submap_info_data_64_t info;
    mach_msg_type_number_t count = VM_REGION_SUBMAP_INFO_COUNT_64;
    kern_return_t result = mach_vm_region_recurse(task, &address, &size, &depth, (vm_region_recurse_info_t)&info, &count);
    if (result != KERN_SUCCESS) break;
    // The shared cache of system libraries is a submap, and no secret is there.
    if (!info.is_submap && (info.protection & VM_PROT_READ) && info.pages_resident + info.pages_swapped_out > 0) {
      regions++;
      for (mach_vm_size_t offset = 0; offset < size;) {
        mach_vm_size_t wanted = size - offset < sizeof block ? size - offset : sizeof block, got = 0;
        if (mach_vm_read_overwrite(task, address + offset, wanted, (mach_vm_address_t)block, &got) == KERN_SUCCESS) {
          total += got;
          if (holds_secret(block, got)) hits++;
        } else {
          failures++;
        }
        // Overlap, so that a secret across two blocks is found.
        offset += wanted > secret_size && offset + wanted < size ? wanted - secret_size : wanted;
      }
    }
    address += size;
  }
  printf("%s regions=%llu bytes=%llu blocks_with_secret=%llu unreadable_blocks=%llu\n", hits ? "SECRET-READ" : "no-secret-found",
         regions, total, hits, failures);
  return hits ? 0 : 3;
}

static int refused(const char *call, kern_return_t result) {
  printf("REFUSED %s: %s (%d)\n", call, mach_error_string(result), result);
  return 2;
}

static int through_task_set(pid_t pid) {
  processor_set_name_t name;
  processor_set_t set;
  kern_return_t result = processor_set_default(mach_host_self(), &name);
  if (result == KERN_SUCCESS) result = host_processor_set_priv(mach_host_self(), name, &set);
  if (result != KERN_SUCCESS) return refused("host_processor_set_priv", result);
  task_array_t tasks;
  mach_msg_type_number_t count;
  result = processor_set_tasks(set, &tasks, &count);
  if (result != KERN_SUCCESS) return refused("processor_set_tasks", result);
  for (mach_msg_type_number_t index = 0; index < count; index++) {
    int owner = 0;
    if (pid_for_task(tasks[index], &owner) == KERN_SUCCESS && owner == pid) return scan(tasks[index]);
  }
  printf("REFUSED processor_set_tasks: the list of %u tasks does not contain the process\n", count);
  return 2;
}

static int arguments(pid_t pid) {
  int name[3] = {CTL_KERN, KERN_PROCARGS2, pid};
  static char buffer[1024 * 1024];
  size_t size = sizeof buffer;
  if (sysctl(name, 3, buffer, &size, NULL, 0) != 0) {
    printf("REFUSED KERN_PROCARGS2: %s\n", strerror(errno));
    return 2;
  }
  printf("%s bytes=%zu\n", holds_secret(buffer, size) ? "SECRET-READ" : "no-secret-found", size);
  return holds_secret(buffer, size) ? 0 : 3;
}

static int attach(pid_t pid) {
  // A process that attaches to one with PT_DENY_ATTACH is killed, so a child does it.
  pid_t child = fork();
  if (child == 0) {
    if (ptrace(PT_ATTACHEXC, pid, 0, 0) != 0) {
      printf("REFUSED PT_ATTACHEXC: %s\n", strerror(errno));
      exit(2);
    }
    printf("ATTACHED PT_ATTACHEXC\n");
    fflush(stdout);
    usleep(200000);
    ptrace(PT_DETACH, pid, (caddr_t)1, 0);
    exit(0);
  }
  int status;
  waitpid(child, &status, 0);
  if (WIFSIGNALED(status)) {
    printf("REFUSED PT_ATTACHEXC: the kernel ended the caller with signal %d\n", WTERMSIG(status));
    return 2;
  }
  return WEXITSTATUS(status);
}

int main(int argc, char **argv) {
  if (argc != 4) return 64;
  pid_t pid = atoi(argv[2]);
  FILE *file = fopen(argv[3], "r");
  if (file == NULL) return 66;
  secret_size = fread(secret, 1, sizeof secret, file);
  fclose(file);
  if (secret_size < 16 || kill(pid, 0) != 0) {
    // Another user's process cannot be signalled, but it exists.
    if (errno != EPERM || secret_size < 16) {
      printf("HARNESS-ERROR no such process or no secret\n");
      return 65;
    }
  }

  if (strcmp(argv[1], "arguments") == 0) return arguments(pid);
  if (strcmp(argv[1], "attach") == 0) return attach(pid);
  if (strcmp(argv[1], "set") == 0) return through_task_set(pid);

  task_t task = MACH_PORT_NULL;
  kern_return_t result;
  if (strcmp(argv[1], "read") == 0) {
    kern_return_t (*task_read)(mach_port_name_t, int, mach_port_name_t *) =
        (kern_return_t(*)(mach_port_name_t, int, mach_port_name_t *))dlsym(RTLD_DEFAULT, "task_read_for_pid");
    if (task_read == NULL) {
      printf("HARNESS-ERROR no task_read_for_pid\n");
      return 69;
    }
    result = task_read(mach_task_self(), pid, &task);
    if (result != KERN_SUCCESS) return refused("task_read_for_pid", result);
  } else {
    result = task_for_pid(mach_task_self(), pid, &task);
    if (result != KERN_SUCCESS) return refused("task_for_pid", result);
  }
  return scan(task);
}
