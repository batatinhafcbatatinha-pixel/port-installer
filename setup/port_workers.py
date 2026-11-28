#!/usr/bin/env python3
"""Workers of a build: how many compile jobs run at once, and the monitor that changes that while the build runs.

The launcher's choice (Settings > Recompilation workers) reaches the setup as PORT_WORKERS:

  unset   the setup's own count, taken once: min(cores - 2, free RAM / gb_per_job), capped by max_jobs
  N       exactly N jobs
  auto    that count is only where the build starts; this monitor then watches the free RAM and the CPU and
          adds a job when there is room for one more, or takes jobs away when memory runs short

What a build step finds in its environment:

  PORT_JOBS             the number of jobs (auto: the number the build starts with)
  PORT_WORKERS_AUTO=1   the monitor is running (only under "auto")
  MAKEFLAGS             -j --jobserver-auth=<name>: a GNU make jobserver held by the monitor. Ninja 1.13+ and GNU
                        make take their jobs from it when they are started WITHOUT a jobs option.

So a tool that starts Ninja, CMake or make uses parallel_args() for the jobs option: under the monitor it is
empty (the jobserver decides), otherwise it is the number. A tool with its own pool of workers reads jobs().

    sys.path.insert(0, <tools/port-installer>/setup)
    import port_workers
    subprocess.run(['cmake', '--build', build_dir, *port_workers.parallel_args(args.jobs)])

Run as a program, it wraps one build step:

    python port_workers.py run --start 6 --gb-per-job 2 -- <command> [arguments ...]

Only the standard library is used (Windows, Linux, macOS).
"""
import argparse
import os
import signal
import subprocess
import sys
import tempfile
import threading
import time

GB = 1024 ** 3
AUTO_VARIABLE = 'PORT_WORKERS_AUTO'
JOBS_VARIABLE = 'PORT_JOBS'


# ---------------------------------------------------------------------------- for the tools of a recompiler

def auto(env=None):
    """True when the monitor runs and holds a jobserver for this build."""
    env = os.environ if env is None else env
    return env.get(AUTO_VARIABLE) == '1' and 'jobserver-auth' in env.get('MAKEFLAGS', '')


def jobs(given=0, default=0, env=None):
    """The number of jobs: given (a --jobs option) when positive, else PORT_JOBS, else default, else cores - 1."""
    env = os.environ if env is None else env
    if given and int(given) > 0:
        return int(given)
    try:
        value = int(env.get(JOBS_VARIABLE, '0'))
    except ValueError:
        value = 0
    if value > 0:
        return value
    if default and int(default) > 0:
        return int(default)
    return max(1, (os.cpu_count() or 2) - 1)


def parallel_args(given=0, default=0, option='--parallel', env=None):
    """The jobs option of a build command: [] under the monitor (the jobserver decides), else [option, N].

    option='-j' gives ['-j', N] for ninja or make called directly."""
    if auto(env):
        return []
    return [option, str(jobs(given, default, env))]


# ---------------------------------------------------------------------------- what the PC is doing

def memory():
    """(free bytes, total bytes) of physical memory; (0, 0) when it cannot be read."""
    if os.name == 'nt':
        import ctypes

        class Status(ctypes.Structure):
            _fields_ = [('length', ctypes.c_uint32), ('load', ctypes.c_uint32),
                        ('total', ctypes.c_uint64), ('free', ctypes.c_uint64),
                        ('page_total', ctypes.c_uint64), ('page_free', ctypes.c_uint64),
                        ('virtual_total', ctypes.c_uint64), ('virtual_free', ctypes.c_uint64),
                        ('extended', ctypes.c_uint64)]
        status = Status()
        status.length = ctypes.sizeof(Status)
        if not ctypes.windll.kernel32.GlobalMemoryStatusEx(ctypes.byref(status)):
            return 0, 0
        return int(status.free), int(status.total)
    if sys.platform == 'darwin':
        try:
            import re
            total = int(subprocess.check_output(['sysctl', '-n', 'hw.memsize'], text=True).strip())
            output = subprocess.check_output(['vm_stat'], text=True)
            page = int(os.sysconf('SC_PAGE_SIZE'))
            pages = 0
            for key in ('Pages free:', 'Pages inactive:'):
                match = re.search(re.escape(key) + r'\s+(\d+)\.', output)
                if match:
                    pages += int(match.group(1))
            return pages * page, total
        except (OSError, ValueError, subprocess.CalledProcessError):
            return 0, 0
    free = total = 0
    try:
        with open('/proc/meminfo', encoding='utf-8') as file:
            for line in file:
                if line.startswith('MemAvailable:'):
                    free = int(line.split()[1]) * 1024
                elif line.startswith('MemTotal:'):
                    total = int(line.split()[1]) * 1024
    except OSError:
        pass
    return free, total


class Cpu:
    """Share of the processors in use since the last call, 0 to 100 (the first call answers 0)."""

    def __init__(self):
        self.last = self._times()

    @staticmethod
    def _times():
        """(busy, total) processor time so far, in any unit; None where the system has no such counters."""
        if os.name == 'nt':
            import ctypes
            idle, kernel, user = ctypes.c_uint64(), ctypes.c_uint64(), ctypes.c_uint64()
            if not ctypes.windll.kernel32.GetSystemTimes(ctypes.byref(idle), ctypes.byref(kernel), ctypes.byref(user)):
                return None
            total = kernel.value + user.value          # kernel time includes idle time
            return total - idle.value, total
        try:
            with open('/proc/stat', encoding='utf-8') as file:
                fields = [int(x) for x in file.readline().split()[1:]]
            idle = fields[3] + (fields[4] if len(fields) > 4 else 0)
            return sum(fields) - idle, sum(fields)
        except (OSError, ValueError, IndexError):
            return None

    def percent(self):
        now = self._times()
        if now is None or self.last is None:
            # macOS: the one-minute load against the number of processors (slower to follow, good enough here).
            try:
                return max(0.0, min(100.0, 100.0 * os.getloadavg()[0] / (os.cpu_count() or 1)))
            except (OSError, AttributeError):
                return 0.0
        busy, total = now[0] - self.last[0], now[1] - self.last[1]
        self.last = now
        return max(0.0, min(100.0, 100.0 * busy / total)) if total > 0 else 0.0


# ---------------------------------------------------------------------------- the jobserver

class Jobserver:
    """A GNU make jobserver: a pool of job tokens. A build runs one job of its own plus one per token it takes.

    Windows: a named semaphore. Linux / macOS: a named pipe with one byte per token."""

    def __init__(self, tokens, capacity):
        self.capacity = max(1, capacity)
        tokens = max(0, min(tokens, self.capacity))
        if os.name == 'nt':
            import ctypes
            self.kernel = ctypes.windll.kernel32
            self.kernel.CreateSemaphoreW.restype = ctypes.c_void_p
            self.kernel.CreateSemaphoreW.argtypes = [ctypes.c_void_p, ctypes.c_long, ctypes.c_long, ctypes.c_wchar_p]
            self.kernel.WaitForSingleObject.argtypes = [ctypes.c_void_p, ctypes.c_uint32]
            self.kernel.ReleaseSemaphore.argtypes = [ctypes.c_void_p, ctypes.c_long, ctypes.c_void_p]
            self.kernel.CloseHandle.argtypes = [ctypes.c_void_p]
            self.name = 'port_workers_%d_%d' % (os.getpid(), int(time.time() * 1000) % 1000000)
            self.handle = self.kernel.CreateSemaphoreW(None, tokens, self.capacity, self.name)
            if not self.handle:
                raise OSError('the jobserver semaphore could not be created')
            self.auth = self.name
        else:
            self.folder = tempfile.mkdtemp(prefix='port-workers-')
            self.path = os.path.join(self.folder, 'jobs')
            os.mkfifo(self.path, 0o600)
            self.fd = os.open(self.path, os.O_RDWR | os.O_NONBLOCK)
            os.write(self.fd, b'+' * tokens)
            self.auth = 'fifo:' + self.path

    def makeflags(self):
        return ' -j --jobserver-auth=' + self.auth

    def take(self):
        """Takes one free token out of the pool; False when every token is in use."""
        if os.name == 'nt':
            return self.kernel.WaitForSingleObject(self.handle, 0) == 0
        try:
            return len(os.read(self.fd, 1)) == 1
        except (BlockingIOError, InterruptedError):
            return False

    def give(self):
        """Puts one token into the pool."""
        if os.name == 'nt':
            return bool(self.kernel.ReleaseSemaphore(self.handle, 1, None))
        try:
            return os.write(self.fd, b'+') == 1
        except (BlockingIOError, InterruptedError):
            return False

    def close(self):
        if os.name == 'nt':
            if self.handle:
                self.kernel.CloseHandle(self.handle)
                self.handle = None
            return
        try:
            os.close(self.fd)
            os.unlink(self.path)
            os.rmdir(self.folder)
        except OSError:
            pass


# ---------------------------------------------------------------------------- the monitor

def reserve_bytes(total):
    """Memory the monitor keeps free for the rest of the PC: 8% of it, at least 1.5 GB."""
    return max(1.5 * GB, 0.08 * total)


def decide(limit, cap, cpu, free, total, per_job, saturated, settled):
    """The number of workers to aim for next.

    limit: workers now; cap: the most allowed; cpu: 0-100; free / total: memory in bytes; per_job: bytes one more
    compile job is expected to need; saturated: every worker is busy; settled: enough time went by since the last
    worker was added for its memory to show."""
    if total <= 0:
        return limit                       # memory cannot be read: leave the count alone
    reserve = reserve_bytes(total)
    if free < reserve / 2:
        return max(1, limit - max(1, limit // 4))
    if free < reserve:
        return max(1, limit - 1)
    if limit < cap and saturated and settled and cpu < 90 and free > reserve + 1.5 * per_job:
        return limit + 1
    return limit


class Monitor(threading.Thread):
    """Follows the PC while a build runs and moves the number of workers between 1 and cap."""

    def __init__(self, server, start, cap, per_job, interval=2.0, settle=6.0, say=print, read_memory=memory, cpu=None):
        super().__init__(daemon=True)
        self.server, self.cap, self.per_job = server, max(1, cap), per_job
        self.limit = max(1, min(start, self.cap))      # workers the pool allows now (one is the build's own)
        self.owed = 0                                  # tokens still to take away (they were in use when asked)
        self.interval, self.settle, self.say = interval, settle, say
        self.read_memory, self.cpu = read_memory, cpu or Cpu()
        self.raised = time.monotonic()
        self.stopping = threading.Event()
        self.lowest = self.highest = self.limit

    def saturated(self):
        """True when no token is free: every worker allowed is in use."""
        if self.server.take():
            self.server.give()
            return False
        return True

    def step(self):
        """One look at the PC; returns the number of workers after it."""
        while self.owed > 0 and self.server.take():
            self.owed -= 1
        cpu = self.cpu.percent()
        free, total = self.read_memory()
        settled = time.monotonic() - self.raised >= self.settle
        want = decide(self.limit, self.cap, cpu, free, total, self.per_job, self.owed == 0 and self.saturated(), settled)
        if want == self.limit:
            return self.limit
        before = self.limit
        if want > self.limit:
            if self.owed > 0:
                self.owed -= 1                 # a token that was never taken away comes back for free
            else:
                self.server.give()
            self.raised = time.monotonic()
        else:
            for _ in range(self.limit - want):
                if not self.server.take():
                    self.owed += 1
        self.limit = want
        self.lowest, self.highest = min(self.lowest, want), max(self.highest, want)
        self.say('workers: %d -> %d  (CPU %d%%, %.1f GB free)' % (before, want, round(cpu), free / GB))
        return self.limit

    def run(self):
        while not self.stopping.wait(self.interval):
            try:
                self.step()
            except Exception as error:         # the build goes on with the workers it has
                self.say('workers: the monitor stopped (%s)' % error)
                return

    def stop(self):
        self.stopping.set()


def run(command, start, cap=0, gb_per_job=2.0, interval=2.0, env=None, say=None):
    """Runs command with a jobserver in its environment and the monitor beside it; returns its exit code."""
    env = dict(os.environ if env is None else env)
    cores = os.cpu_count() or 1
    cap = cap if cap and cap > 0 else cores
    start = max(1, min(start if start and start > 0 else max(1, cores - 2), cap))
    if say is None:
        def say(text):
            print(text, flush=True)
    server = Jobserver(start - 1, cap)
    env[AUTO_VARIABLE] = '1'
    env[JOBS_VARIABLE] = str(start)
    env['MAKEFLAGS'] = server.makeflags()
    env.pop('CMAKE_BUILD_PARALLEL_LEVEL', None)        # it would become a jobs option and switch the jobserver off
    monitor = Monitor(server, start, cap, gb_per_job * GB, interval=interval, say=say)
    say('workers: automatic, starting with %d of at most %d (the monitor follows free RAM and CPU)' % (start, cap))
    process = None
    try:
        process = subprocess.Popen(command, env=env)

        def forward(number, frame):
            if process.poll() is None:
                process.terminate()
        for name in ('SIGTERM', 'SIGINT', 'SIGBREAK'):
            if hasattr(signal, name):
                try:
                    signal.signal(getattr(signal, name), forward)
                except (ValueError, OSError):
                    pass
        monitor.start()
        code = process.wait()
    except FileNotFoundError:
        say('workers: command not found: %s' % command[0])
        code = 127
    finally:
        monitor.stop()
        if monitor.is_alive():
            monitor.join(interval + 1)
        server.close()
    if monitor.lowest != monitor.highest:
        say('workers: between %d and %d during this step' % (monitor.lowest, monitor.highest))
    return code


def main(argv=None):
    parser = argparse.ArgumentParser(description='Build workers: the monitor of free RAM and CPU.')
    sub = parser.add_subparsers(dest='action', required=True)
    wrap = sub.add_parser('run', help='run one build step under the monitor')
    wrap.add_argument('--start', type=int, default=0, help='workers the build starts with (default: cores - 2)')
    wrap.add_argument('--cap', type=int, default=0, help='the most workers (default: every core)')
    wrap.add_argument('--gb-per-job', type=float, default=2.0, help='memory one compile job is expected to need')
    wrap.add_argument('--interval', type=float, default=2.0, help='seconds between two looks at the PC')
    wrap.add_argument('command', nargs=argparse.REMAINDER)
    sub.add_parser('status', help='print the cores, the memory and the CPU in use')
    args = parser.parse_args(argv)
    if args.action == 'status':
        cpu = Cpu()
        time.sleep(0.5)
        free, total = memory()
        print('cores %d  CPU %d%%  memory %.1f GB free of %.1f GB' % (os.cpu_count() or 1, round(cpu.percent()), free / GB, total / GB))
        return 0
    command = args.command[1:] if args.command[:1] == ['--'] else args.command
    if not command:
        parser.error('run needs a command after --')
    return run(command, args.start, args.cap, args.gb_per_job, args.interval)


if __name__ == '__main__':
    sys.exit(main())
