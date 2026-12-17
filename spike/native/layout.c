// Prints the numbers that managed code has to know, from the headers of this system.
#include <errno.h>
#include <fcntl.h>
#include <libproc.h>
#include <poll.h>
#include <signal.h>
#include <spawn.h>
#include <stddef.h>
#include <stdint.h>
#include <stdio.h>
#include <sys/ptrace.h>
#include <sys/resource.h>
#include <sys/socket.h>
#include <sys/stat.h>
#include <sys/syslimits.h>
#include <sys/ucred.h>
#include <sys/un.h>
#include <termios.h>

#define NUMBER(x) printf("%s=%lld\n", #x, (long long)(x))

// Not in a header, but exported by libSystem.
extern int csr_get_active_config(uint32_t *config);

int main(void) {
  NUMBER(sizeof(struct xucred));
  NUMBER(offsetof(struct xucred, cr_uid));
  NUMBER(XUCRED_VERSION);
  NUMBER(SOL_LOCAL);
  NUMBER(LOCAL_PEERCRED);
  NUMBER(LOCAL_PEERPID);
  NUMBER(LOCAL_PEEREPID);
  NUMBER(LOCAL_PEERTOKEN);
  NUMBER(sizeof(((struct sockaddr_un *)0)->sun_path));
  NUMBER(sizeof(struct termios));
  NUMBER(offsetof(struct termios, c_iflag));
  NUMBER(offsetof(struct termios, c_lflag));
  NUMBER(offsetof(struct termios, c_cc));
  NUMBER(ECHO);
  NUMBER(ECHONL);
  NUMBER(ICANON);
  NUMBER(ISIG);
  NUMBER(IEXTEN);
  NUMBER(ICRNL);
  NUMBER(VMIN);
  NUMBER(VTIME);
  NUMBER(VEOF);
  NUMBER(VERASE);
  NUMBER(VKILL);
  NUMBER(VWERASE);
  NUMBER(_POSIX_VDISABLE);
  NUMBER(TCSAFLUSH);
  NUMBER(MAX_CANON);
  NUMBER(MAX_INPUT);
  NUMBER(PT_DENY_ATTACH);
  NUMBER(RLIMIT_CORE);
  NUMBER(sizeof(struct rlimit));
  NUMBER(PROC_PIDVNODEPATHINFO);
  NUMBER(sizeof(struct proc_vnodepathinfo));
  NUMBER(offsetof(struct proc_vnodepathinfo, pvi_cdir.vip_path));
  NUMBER(POSIX_SPAWN_CLOEXEC_DEFAULT);
  NUMBER(POSIX_SPAWN_SETSID);
  NUMBER(POSIX_SPAWN_SETSIGDEF);
  NUMBER(POSIX_SPAWN_SETSIGMASK);
  NUMBER(sizeof(posix_spawnattr_t));
  NUMBER(sizeof(posix_spawn_file_actions_t));
  NUMBER(sizeof(sigset_t));
  NUMBER(sizeof(struct stat));
  NUMBER(O_CLOEXEC);
  NUMBER(O_NOCTTY);
  NUMBER(O_NONBLOCK);
  NUMBER(O_EXLOCK);
  NUMBER(F_GETPATH);
  NUMBER(EAGAIN);
  NUMBER(PATH_MAX);
  uint32_t config = 0;
  int answer = csr_get_active_config(&config);
  printf("csr_get_active_config=%d:0x%x task_for_pid_allowed=%d\n", answer, config, (config & 4) != 0);
  return 0;
}
