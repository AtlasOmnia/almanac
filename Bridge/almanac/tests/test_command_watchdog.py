"""Run HermesCommand's actual command supervisor with inert platform/handler seams.

No app launch/EventKit: compile the source-bound supervisor into a disposable Swift
CLI. A blocked main actor must exit at its real 25 s deadline. This is not native
calendar integration evidence. Optional ALMANAC_WATCHDOG_SOURCE permits baseline RED.
"""
import json
import os
from pathlib import Path
import subprocess
import time


ROOT = Path(__file__).resolve().parents[3]


def test_command_only_watchdog_with_blocked_main_actor(tmp_path):
    source = Path(os.environ.get('ALMANAC_WATCHDOG_SOURCE', ROOT / 'Sources/Almanac/Store/HermesCommand.swift')).read_text()
    supervisor = source.split('enum HermesCommand {', 1)[1].split('    struct Failure:', 1)[0]
    # Preserve the real command supervisor, swapping only unavailable system boundaries.
    swift = '''import Foundation
final class NSApplication {
    static let shared = NSApplication()
    enum Policy { case prohibited }
    func setActivationPolicy(_ policy: Policy) {}
}
enum EditGuard { struct Failure: Error { let code: String; let message: String } }
enum HermesCommand {
''' + supervisor + '''
    struct Failure: Error {
        let code: String; let message: String
        static func bad(_ message: String) -> Failure { Failure(code: "bad_request", message: message) }
    }
    @MainActor final class Handler {
        func handle(_ req: [String: Any]) async throws -> [String: Any] {
            if req["op"] as? String == "blocked" { Thread.sleep(forTimeInterval: 60) }
            return ["synthetic": true]
        }
    }
}
HermesCommand.runIfRequested()
print("normal-mode-returned")
'''
    src = tmp_path / 'Watchdog.swift'
    binary = tmp_path / 'watchdog'
    src.write_text(swift)
    subprocess.run(['/usr/bin/swiftc', str(src), '-o', str(binary)], check=True, capture_output=True, text=True, timeout=90)
    normal = subprocess.run([str(binary)], check=True, capture_output=True, text=True, timeout=3)
    assert normal.stdout.strip() == 'normal-mode-returned'
    request = tmp_path / 'request.json'
    request.write_text('{"op":"fast"}')
    result = Path(str(request) + '.result.json')
    fast = subprocess.run([str(binary), f'--hermes-command={request}'], capture_output=True, text=True, timeout=3)
    assert fast.returncode == 0 and json.loads(result.read_text()) == {'ok': True, 'synthetic': True}
    request.write_text('{"op":"blocked"}')
    result.unlink()
    start = time.monotonic()
    try:
        hung = subprocess.run([str(binary), f'--hermes-command={request}'], capture_output=True, text=True, timeout=28)
    except subprocess.TimeoutExpired:
        raise AssertionError('command-only supervisor did not self-exit with its main actor blocked') from None
    elapsed = time.monotonic() - start
    assert hung.returncode == 124, hung
    assert 24 <= elapsed < 28, elapsed
    out = json.loads(result.read_text())
    assert out['ok'] is False and out['code'] == 'timeout'
