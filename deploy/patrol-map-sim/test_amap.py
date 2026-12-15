import json
import unittest
from unittest.mock import patch
import amap_api as api

@patch.object(api, 'config', return_value=('js','secret','web'))
class Campus(unittest.TestCase):
    def test_config(self, _):
        from unittest.mock import Mock
        h = Mock(path='/amap/config', headers={'Host':'127.0.0.1:8765'})
        h.server.server_port = 8765
        api.handle(h)
        h.reply.assert_called_once_with({'key':'js','web':True})
        h.path = '/_AMapService/v3/place/text'
        api.handle(h)
        h.reply.assert_called_with({},403)
        h.path = '/amap/config'
        h.headers['Host'] = 'external.example'
        api.handle(h)
        h.reply.assert_called_with({},403)

    def test_invalid(self, _):
        with patch.object(api,'get') as get:
            for p in ([35,120], [float('nan'),36], [100,100]):
                with self.assertRaises(ValueError):
                    api.call('check',dict(a=p))
            get.assert_not_called()

    def test_empty(self, _):
        with patch.object(api,'get',return_value=json.dumps(dict(status='1',regeocode=dict(formatted_address='x')))):
            self.assertEqual(api.call('check',dict(a=[120,36]))['roadinters'],0)

    def test_error(self, _):
        with patch.object(api,'get',return_value='{"status":"0","infocode":"10001"}'):
            with self.assertRaisesRegex(ValueError,'10001'):
                api.call('search',dict(q='test'))

