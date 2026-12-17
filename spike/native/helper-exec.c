// Ways to run exactly the file that was checked: through its descriptor, and with a lock that keeps writers away.
#include <errno.h>
#include <fcntl.h>
#include <signal.h>
#include <spawn.h>
#include <stdio.h>
#include <string.h>
#include <sys/wait.h>
#include <unistd.h>

int main(int argc, char **argv) {
  if (argc != 2) return 64;
  if (strcmp(argv[1], "30") == 0) {
    sleep(30);
    return 0;
  }
  char path[64], content;
  int file = open(argv[1], O_RDONLY);
  if (file < 0) return 66;
  snprintf(path, sizeof path, "/dev/fd/%d", file);
  char *arguments[] = {"sample", NULL}, *environment[] = {NULL};
  pid_t child;
  int error = posix_spawn(&child, path, NULL, NULL, arguments, environment);
  if (error == 0) waitpid(child, NULL, 0);
  printf("exec_through_descriptor=%s", error == 0 ? "ok" : strerror(error));

  int locked = open(argv[1], O_RDONLY | O_EXLOCK | O_NONBLOCK);
  int writer = open(argv[1], O_RDWR);
  printf(" exclusive_lock=%s writer_while_locked=%s", locked >= 0 ? "ok" : strerror(errno),
         writer >= 0 && pread(writer, &content, 1, 0) == 1 && pwrite(writer, &content, 1, 0) == 1 ? "can write" : strerror(errno));
  printf(" write_while_running=");
  pid_t running = fork();
  if (running == 0) {
    execl(argv[1], argv[1], "30", (char *)NULL);
    _exit(127);
  }
  usleep(300000);
  int late = open(argv[1], O_RDWR);
  printf("%s\n", late >= 0 ? "can open for writing" : strerror(errno));
  kill(running, 9);
  waitpid(running, NULL, 0);
  return 0;
}
