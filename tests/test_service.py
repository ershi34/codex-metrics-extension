import importlib.util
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

    def test_unknown_tool(self):
        with self.assertRaises(LookupError):
            bridge.respond({'method': 'tools/call', 'params': {'name': 'missing'}})


if __name__ == '__main__':
    unittest.main()
