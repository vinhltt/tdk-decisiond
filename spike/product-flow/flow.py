#!/usr/bin/env python3
"""Takes the published broker from setup to lock on macOS and looks at it from outside while it holds keys.

usage: flow.py <folder with tdkd and tdkd-broker> <folder with the probes> <label>
Prints RESULT lines. All keys are generated here.
"""
import fcntl
import http.client
import http.server
import json
import os
import pty
import secrets
import select
import shutil
import signal
import socket
import subprocess
import sys
import tempfile
import termios
import threading
import time

programs, tools, label = sys.argv[1:4]
broker, client = os.path.join(programs, "tdkd-broker"), os.path.join(programs, "tdkd")
# Short, because the path of the socket below it must fit into 103 bytes.
home = tempfile.mkdtemp(prefix="flow-", dir="/private/tmp")
base = {"HOME": home, "USER": "sample", "LOGNAME": "sample", "TERM": "xterm", "PATH": "/usr/bin:/bin", "LANG": "en_US.UTF-8"}
passphrase = "SAMPLE-" + secrets.token_hex(24)
vault_key, env_key = "SAMPLE-vault-" + secrets.token_hex(24), "SAMPLE-env-" + secrets.token_hex(24)
socket_path = home + "/Library/Application Support/tdkd/run/broker.sock"
received = []


def result(name, text):
    for secret in (passphrase, vault_key, env_key):
        text = text.replace(secret, "<SECRET>")
    print("RESULT|flow|%s %s|%s" % (label, name, " ".join(text.split())[:700]), flush=True)


class Upstream(http.server.BaseHTTPRequestHandler):
    def do_POST(self):
        self.rfile.read(int(self.headers.get("Content-Length", 0)))
        received.append(self.headers.get("Authorization"))
        body = b'{"answers":{},"usage":{"input_tokens":7}}'
        self.send_response(200)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def log_message(self, *_):
        pass


def terminal(arguments, steps, variables=None, limit=40):
    """Runs a command in a terminal of its own; returns its exit code (None when it hangs), the screen and the time."""
    master, slave = pty.openpty()
    started = time.monotonic()
    child = os.fork()
    if child == 0:
        os.setsid()
        fcntl.ioctl(slave, termios.TIOCSCTTY, 0)
        for descriptor in (0, 1, 2):
            os.dup2(slave, descriptor)
        os.closerange(3, 256)
        os.execve(broker, [broker, *arguments], {**base, **(variables or {})})
    os.close(slave)
    screen, searched, steps, code = "", 0, list(steps), None
    while time.monotonic() - started < limit:
        if select.select([master], [], [], 0.05)[0]:
            try:
                screen += os.read(master, 65536).decode(errors="replace")
            except OSError:
                pass
        while steps and steps[0][0] in screen[searched:]:
            searched = screen.index(steps[0][0], searched) + len(steps[0][0])
            time.sleep(0.05)
            os.write(master, steps.pop(0)[1].encode())
        ended, status = os.waitpid(child, os.WNOHANG)
        if ended:
            code = os.waitstatus_to_exitcode(status)
            break
    if code is None:
        os.kill(child, signal.SIGKILL)
        os.waitpid(child, 0)
    elapsed = time.monotonic() - started
    # Closing the terminal sends a hang-up to whatever still belongs to it.
    os.close(master)
    return code, screen, elapsed


def step(name, arguments, steps, variables=None):
    code, screen, elapsed = terminal(arguments, steps, variables)
    result(name, "exit=%s in %.1fs %s" % (code, elapsed, "" if code == 0 else screen[-500:]))
    for secret in (passphrase, vault_key, env_key):
        if secret in screen:
            result(name, "SECRET-ON-SCREEN")
    return code == 0, screen


class Connection(http.client.HTTPConnection):
    def connect(self):
        self.sock = socket.socket(socket.AF_UNIX)
        self.sock.settimeout(20)
        self.sock.connect(socket_path)


def call(method, path, headers=None, body=None):
    connection = Connection("broker")
    connection.request(method, path, body, {"X-Tdkd-Protocol": "1", **(headers or {})})
    response = connection.getresponse()
    return response.status, response.read().decode()


def forward(binding):
    status, _ = call("POST", "/forward", {
        "X-Tdkd-Profile": "sample-dev", "X-Tdkd-Binding": binding, "X-Tdkd-Upstream-Method": "POST",
        "X-Tdkd-Upstream-Path": "/v1/systemone", "Content-Type": "application/json"}, '{"model":"sample-1"}')
    return status


def run(*command):
    process = subprocess.Popen(command, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, stdin=subprocess.DEVNULL, text=True,
                               env=base, errors="replace", start_new_session=True)
    try:
        text = process.communicate(timeout=20)[0]
        return process.returncode, text
    except subprocess.TimeoutExpired:
        # The command may have started something as root.
        subprocess.run(["sudo", "/bin/kill", "-KILL", "-%d" % process.pid])
        return 124, "TIMEOUT " + process.communicate()[0]


def daemons():
    return [int(line) for line in subprocess.run(["pgrep", "-f", broker + " unlock"], capture_output=True, text=True).stdout.split()]


def look(pid, name, secret):
    file = os.path.join(home, "secret")
    with open(file, "w") as output:
        output.write(secret)
    for probe, command in (
            ("KERN_PROCARGS2", [tools + "/memread", "arguments"]),
            ("task_for_pid", [tools + "/memread-debugger", "control"]),
            ("task_read_for_pid", [tools + "/memread-debugger", "read"]),
            ("ptrace", [tools + "/memread-debugger", "attach"]),
            ("task_for_pid as root", ["sudo", tools + "/memread-debugger", "control"])):
        code, text = run(*command, str(pid), file)
        result("%s: %s" % (name, probe), "exit=%d %s" % (code, text))
    code, text = run("ps", "eww", "-p", str(pid))
    result("%s: ps eww" % name, "SECRET-READ" if secret in text else "no-secret " + text.splitlines()[-1][:200])
    os.remove(file)


def main():
    server = http.server.ThreadingHTTPServer(("127.0.0.1", 0), Upstream)
    threading.Thread(target=server.serve_forever, daemon=True).start()
    origin = "http://127.0.0.1:%d" % server.server_port
    unlock = ("Vault passphrase: ", passphrase + "\n")
    ok, _ = step("setup", ["setup"], [
        ("Generate a strong passphrase", "n\n"), ("New passphrase: ", passphrase + "\n"),
        ("Type it again: ", passphrase + "\n"), ("Create a recovery key?", "n\n")])
    if not ok:
        return
    step("profile add", ["profile", "add", "sample-dev"], [unlock])
    for name in ("sample-one", "sample-two"):
        step("endpoint add", ["endpoint", "add", name, "--profile", "sample-dev", "--origin", origin, "--format", "systemone",
                              "--auth-header", "Authorization"], [unlock, ("Enter for none", "\n")])
    step("key add", ["key", "add", "--profile", "sample-dev", "--provider", "sample-one"],
         [unlock, ("Key for sample-one", vault_key + "\n")])
    step("key add --source env", ["key", "add", "--profile", "sample-dev", "--provider", "sample-two", "--source", "env",
                                  "--key-env", "SAMPLE_KEY"], [unlock])
    ok, screen = step("unlock", ["unlock", "--key-env", "SAMPLE_KEY"], [unlock], {"SAMPLE_KEY": env_key, "SAMPLE_OTHER": "x"})
    if not ok:
        return
    time.sleep(1)
    running = daemons()
    result("after unlock the terminal is closed", "brokers=%d socket=%s" % (len(running), os.path.exists(socket_path)))
    if len(running) != 1:
        return
    pid = running[0]
    result("process", run("ps", "-o", "pid=,ppid=,pgid=,sess=,tty=,stat=,command=", "-p", str(pid))[1])
    result("descriptors", run("/bin/sh", "-c", "/usr/sbin/lsof -nP -p %d | awk 'NR > 1 && $4 ~ /^([0-9]|cwd)/ {print $4 \"=\" $5 \":\" $9}'" % pid)[1])
    result("forward", "status=%d/%d key_from_vault=%s key_from_environment=%s" % (
        forward("sample-one"), forward("sample-two"), received[0] == "Bearer " + vault_key, received[-1] == "Bearer " + env_key))
    result("tdkd status", "exit=%d %s" % run(client, "status"))
    look(pid, "vault key", vault_key)
    look(pid, "environment key", env_key)
    with open(home + "/Library/Application Support/tdkd/state/audit.log") as log:
        lines = [json.loads(line) for line in log]
    result("audit", "caller pid known=%s caller cwd=%s" % (lines[-1].get("caller_pid") == os.getpid(), lines[-1].get("caller_cwd")))
    modes = subprocess.run(["find", home + "/Library/Application Support/tdkd", "-exec", "stat", "-f", "%Sp %N", "{}", ";"],
                           capture_output=True, text=True).stdout.replace(home, "~")
    result("modes of the files", " ".join(modes.split("\n")))
    step("second unlock takes over", ["unlock", "--key-env", "SAMPLE_KEY"], [unlock], {"SAMPLE_KEY": env_key})
    time.sleep(1)
    running = daemons()
    result("brokers after the takeover", "count=%d replaced=%s forward=%d" % (len(running), pid not in running, forward("sample-one")))
    code, text = run(broker, "lock")
    time.sleep(1)
    result("lock", "exit=%d %s brokers=%d socket=%s" % (code, text, len(daemons()), os.path.exists(socket_path)))
    leaked = subprocess.run(["grep", "-raqF", vault_key, home]).returncode
    result("vault key in the files of the user", "grep exit=%d" % leaked)


try:
    main()
finally:
    subprocess.run(["pkill", "-9", "-f", broker + " unlock"])
    shutil.rmtree(home, ignore_errors=True)
