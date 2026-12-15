"""Disposable real Hermes Webapp listener, using the upstream listener test fixture setup.
No CLI bootstrap, model turn, live profile, provider credential, or native calendar call.
Run only via webapp-integration.mjs, which supplies a scrubbed environment and owned HOME.
"""
import asyncio
import json
import os
from pathlib import Path
import sys

CORE = Path(os.environ['WEBVIEW_CORE']).resolve()
sys.path.insert(0, str(CORE))
ROOT = Path(os.environ['WEBVIEW_RUN']).resolve()


async def main():
    from gateway.control_socket import GatewayControlServer
    from gateway.run import GatewayRunner
    from gateway.run_api import stop_gateway_api
    from gateway.run_runtime_listener import start_gateway_runtime_api
    from gateway.session_authority import initialize_session_authority
    from gateway.webapp_listener import register_control_verbs
    from hermes_constants import get_default_hermes_root, get_hermes_home
    import hermes_cli.webapp

    home = get_hermes_home()
    assert home.resolve().is_relative_to(ROOT)
    assert get_default_hermes_root().resolve().is_relative_to(ROOT)
    hermes_cli.webapp.webapp_dist_dir = lambda _root: Path(os.environ['WEBVIEW_DIST'])
    runner = GatewayRunner()
    runner.session_control_server = GatewayControlServer(home)  # verbs only, no host control socket
    runner.session_runtime_descriptor = {'runtime_protocol': 1, 'state': 'ready', 'capabilities': [], 'served_profiles': []}
    await initialize_session_authority(runner, profile_id=str(home), instance_id='almanac-webview-fixture')
    await start_gateway_runtime_api(runner)
    register_control_verbs(runner, home, links_checked=False)  # normal printed launch link on macOS
    assert runner.webapp_status['state'] == 'serving', runner.webapp_status
    origin = runner.session_api.api_origin

    def ask(verb):
        raw = json.dumps({'protocol': 1, 'verb': verb, 'id': 1, 'params': {}}).encode()
        return json.loads(runner.session_control_server.handle_request_line(raw, 'fixture-same-user'))

    (ROOT / 'ready.json').write_text(json.dumps({'origin': origin, 'home_is_owned': True, 'core': str(CORE)}))
    try:
        while True:
            request = ROOT / 'request.json'
            if not request.exists():
                await asyncio.sleep(.05)
                continue
            command = json.loads(request.read_text())
            request.unlink()
            action = command['action']
            if action == 'launch':
                response = ask('webapp-launch')
            elif action == 'sign-out':
                response = ask('webapp-sign-out')
            elif action == 'stop':
                break
            else:
                raise ValueError(action)
            (ROOT / 'response.json').write_text(json.dumps(response))
    finally:
        await stop_gateway_api(runner.session_api)
        (ROOT / 'stopped.json').write_text(json.dumps({'listener_stopped': True}))


if __name__ == '__main__':
    asyncio.run(main())
