import importlib.util
import json
import subprocess
import sys
from pathlib import Path
import unittest
from unittest.mock import patch

spec = importlib.util.spec_from_file_location('bridge', Path(__file__).parents[1] / 'service.py')
bridge = importlib.util.module_from_spec(spec)
spec.loader.exec_module(bridge)


class BridgeTests(unittest.TestCase):
    def test_initialize_does_not_launch(self):
        with patch.object(bridge, 'launch') as launch:
            reply = bridge.respond({'method': 'initialize', 'params': {'protocolVersion': '2024-11-05'}})
            self.assertEqual(reply['serverInfo']['name'], 'codex-metrics')
            launch.assert_not_called()

    def test_tools(self):
        self.assertEqual({tool['name'] for tool in bridge.respond({'method': 'tools/list'})['tools']},
                         {'show_metrics', 'metrics_status'})

    def test_show(self):
        with patch.object(bridge, 'launch') as launch:
            reply = bridge.respond({'method': 'tools/call', 'params': {'name': 'show_metrics'}})
            launch.assert_called_once_with()
            self.assertIn('content', reply)

    def test_stdio_is_valid_utf8_with_chinese_tool_names(self):
        messages = [dict(jsonrpc='2.0', id=1, method='tools/list')]
        request = (chr(10).join(json.dumps(message) for message in messages) + chr(10)).encode('utf-8')
        reply = subprocess.run([sys.executable, '-I', '-B', str(Path(__file__).parents[1] / 'service.py')],
                               input=request, capture_output=True, check=True, timeout=10)
        parsed = json.loads(reply.stdout.decode('utf-8'))
        self.assertEqual(len(parsed['result']['tools']), 2)

    def test_unknown_tool(self):
        with self.assertRaises(LookupError):
            bridge.respond({'method': 'tools/call', 'params': {'name': 'missing'}})


if __name__ == '__main__':
    unittest.main()
