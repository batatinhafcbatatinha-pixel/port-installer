"""Workers of a build: the choice a tool reads, the jobserver and the monitor (setup/port_workers.py)."""
import os
import subprocess
import sys
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / 'setup'))

import port_workers  # noqa: E402
import setup_posix  # noqa: E402

GB = port_workers.GB


class FakeCpu:
    def __init__(self, value):
        self.value = value

    def percent(self):
        return self.value


class ToolSideTest(unittest.TestCase):
    def test_jobs_come_from_the_option_then_the_environment_then_the_default(self):
        self.assertEqual(port_workers.jobs(5, env={'PORT_JOBS': '3'}), 5)
        self.assertEqual(port_workers.jobs(0, env={'PORT_JOBS': '3'}), 3)
        self.assertEqual(port_workers.jobs(0, default=7, env={}), 7)
        self.assertEqual(port_workers.jobs(0, default=7, env={'PORT_JOBS': 'x'}), 7)
        self.assertGreaterEqual(port_workers.jobs(0, env={}), 1)

    def test_no_jobs_option_under_the_monitor(self):
        monitored = {'PORT_WORKERS_AUTO': '1', 'MAKEFLAGS': ' -j --jobserver-auth=x', 'PORT_JOBS': '4'}
        self.assertEqual(port_workers.parallel_args(8, env=monitored), [])
        self.assertEqual(port_workers.parallel_args(8, env={'PORT_JOBS': '4'}), ['--parallel', '8'])
        self.assertEqual(port_workers.parallel_args(0, env={'PORT_JOBS': '4'}, option='-j'), ['-j', '4'])
        # The flag without a jobserver (a setup from before the monitor) is not enough.
        self.assertEqual(port_workers.parallel_args(2, env={'PORT_WORKERS_AUTO': '1'}), ['--parallel', '2'])


class DecideTest(unittest.TestCase):
    def decide(self, limit=4, cap=8, cpu=50, free=10, total=32, per_job=2, saturated=True, settled=True):
        return port_workers.decide(limit, cap, cpu, free * GB, total * GB, per_job * GB, saturated, settled)

    def test_adds_a_worker_when_there_is_room(self):
        self.assertEqual(self.decide(), 5)

    def test_waits_while_workers_are_idle_the_cpu_is_full_or_the_last_one_is_new(self):
        self.assertEqual(self.decide(saturated=False), 4)
        self.assertEqual(self.decide(cpu=97), 4)
        self.assertEqual(self.decide(settled=False), 4)
        self.assertEqual(self.decide(limit=8), 8)

    def test_memory_for_one_more_job_is_needed(self):
        reserve = port_workers.reserve_bytes(32 * GB) / GB
        self.assertEqual(self.decide(free=reserve + 2.5), 4)      # less than a job and a half above the reserve
        self.assertEqual(self.decide(free=reserve + 3.5), 5)

    def test_takes_workers_away_when_memory_runs_short(self):
        reserve = port_workers.reserve_bytes(32 * GB) / GB
        self.assertEqual(self.decide(free=reserve - 0.2), 3)
        self.assertEqual(self.decide(limit=8, free=reserve / 2 - 0.2), 6)
        self.assertEqual(self.decide(limit=1, free=0.1), 1)

    def test_unreadable_memory_changes_nothing(self):
        self.assertEqual(port_workers.decide(4, 8, 10, 0, 0, 2 * GB, True, True), 4)


class JobserverTest(unittest.TestCase):
    def test_tokens_go_out_and_come_back(self):
        server = port_workers.Jobserver(2, 8)
        try:
            self.assertIn('--jobserver-auth=', server.makeflags())
            self.assertTrue(server.take())
            self.assertTrue(server.take())
            self.assertFalse(server.take())
            self.assertTrue(server.give())
            self.assertTrue(server.take())
        finally:
            server.close()

    def test_monitor_moves_the_pool(self):
        server = port_workers.Jobserver(1, 8)            # 2 workers: the build's own and one token
        said = []
        free = [20 * GB]
        monitor = port_workers.Monitor(server, 2, 8, 2 * GB, settle=0, say=said.append,
                                       read_memory=lambda: (free[0], 32 * GB), cpu=FakeCpu(40))
        try:
            self.assertEqual(monitor.step(), 2)          # the token is free: nobody is waiting for a worker
            self.assertTrue(server.take())               # the build takes it
            self.assertEqual(monitor.step(), 3)          # busy and room to spare: one more
            self.assertTrue(server.take())
            self.assertFalse(server.take())
            free[0] = 0.5 * GB                           # memory is almost gone: 3 -> 2, the token is in use
            self.assertEqual(monitor.step(), 2)
            self.assertEqual(monitor.owed, 1)
            server.give()                                # a job ends ...
            free[0] = 2.0 * GB                           # ... short of memory still: 2 -> 1
            self.assertEqual(monitor.step(), 1)
            self.assertEqual(monitor.owed, 1)            # the returned token was kept; the other is still out
            self.assertFalse(server.take())
            self.assertTrue(any('3 -> 2' in line for line in said), said)
        finally:
            server.close()


class RunTest(unittest.TestCase):
    def test_the_step_runs_with_the_jobserver_and_its_exit_code_comes_back(self):
        said = []
        script = ('import os, sys; '
                  'ok = os.environ.get("PORT_WORKERS_AUTO") == "1" and "jobserver-auth" in os.environ.get("MAKEFLAGS", "") '
                  'and os.environ.get("PORT_JOBS") == "3" and "CMAKE_BUILD_PARALLEL_LEVEL" not in os.environ; '
                  'sys.exit(7 if ok else 1)')
        env = dict(os.environ, CMAKE_BUILD_PARALLEL_LEVEL='9')
        code = port_workers.run([sys.executable, '-c', script], 3, cap=6, interval=0.05, env=env, say=said.append)
        self.assertEqual(code, 7)
        self.assertTrue(said and 'starting with 3 of at most 6' in said[0], said)

    def test_command_line(self):
        done = subprocess.run([sys.executable, str(ROOT / 'setup/port_workers.py'), 'run', '--start', '2', '--',
                               sys.executable, '-c', 'import os; print("jobs=" + os.environ["PORT_JOBS"])'],
                              capture_output=True, text=True, timeout=60)
        self.assertEqual(done.returncode, 0, done.stderr)
        self.assertIn('jobs=2', done.stdout)
        status = subprocess.run([sys.executable, str(ROOT / 'setup/port_workers.py'), 'status'],
                                capture_output=True, text=True, timeout=60)
        self.assertEqual(status.returncode, 0, status.stderr)
        self.assertIn('cores', status.stdout)

    def test_reads_this_pc(self):
        free, total = port_workers.memory()
        self.assertGreater(total, 0)
        self.assertTrue(0 < free <= total)
        self.assertTrue(0 <= port_workers.Cpu().percent() <= 100)


class SetupChoiceTest(unittest.TestCase):
    def test_setup_reads_the_launchers_choice(self):
        self.assertEqual(setup_posix.workers_choice(4, {'PORT_WORKERS': 'auto'}), (4, False))
        self.assertEqual(setup_posix.workers_choice(0, {'PORT_WORKERS': '6'}), (6, False))
        self.assertEqual(setup_posix.workers_choice(0, {'PORT_WORKERS': 'auto'}), (0, True))
        self.assertEqual(setup_posix.workers_choice(0, {}), (0, False))
        self.assertEqual(setup_posix.workers_choice(0, {'PORT_WORKERS': 'junk'}), (0, False))

    def test_step_command_under_the_monitor(self):
        command = setup_posix.workers_command(Path('port_workers.py'), 3, {'gb_per_job': 2}, ['cmake', '--build', 'x'])
        self.assertEqual(command[1:], ['port_workers.py', 'run', '--start', '3', '--gb-per-job', '2.0', '--',
                                       'cmake', '--build', 'x'])


if __name__ == '__main__':
    unittest.main()
