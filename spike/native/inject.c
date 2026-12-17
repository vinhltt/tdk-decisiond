// A library that someone might put into the broker. Its constructor leaves a line in the file INJECT_MARKER names, and says
// whether it can see the key variable.
#include <fcntl.h>
#include <mach-o/dyld.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <unistd.h>

__attribute__((constructor)) static void injected(void) {
  const char *marker = getenv("INJECT_MARKER");
  if (marker == NULL) return;
  int file = open(marker, O_WRONLY | O_CREAT | O_APPEND, 0600);
  if (file < 0) return;
  char program[1024] = "?";
  uint32_t size = sizeof program;
  _NSGetExecutablePath(program, &size);
  const char *base = strrchr(program, '/');
  dprintf(file, "loaded pid=%d program=%s sees_key=%d\n", getpid(), base ? base + 1 : program, getenv("MACSPIKE_KEY") != NULL);
  close(file);
}
