import unittest
from unittest.mock import patch
from area import patrol, forks

BOX=[[120,36],[120.004,36],[120.004,36.004],[120,36.004]]
X=[[119.999,36.002],[120.005,36.002]]
Y=[[120.002,35.999],[120.002,36.005]]

class TestArea(unittest.TestCase):
    def owned(self,lines,flat=True):
        return patrol(dict(polygon=BOX,station=[120,36.002],network=dict(source='owned',crs='GCJ-02',at_grade=flat,lines=lines)))

    def test_clip_close(self):
        d=self.owned([X,Y,X])
        self.assertEqual(len(d['junctions']),1)
        self.assertAlmostEqual(d['total'],(90400+111000)*.004)
        self.assertEqual(d['covered'],d['total'])
        self.assertEqual(d['route'][0][0],d['route'][-1][-1])
        for a,b in zip(d['route'],d['route'][1:]):
            self.assertEqual(a[-1],b[0])

    def test_bridge(self):
        d=self.owned([X,Y],False)
        self.assertFalse(d['junctions'])
        self.assertTrue(d['missing'])
        self.assertLess(d['covered'],d['total'])

    def test_empty(self):
        with self.assertRaises(ValueError):
            self.owned([[[120.01,36],[120.02,36]]])
        with self.assertRaises(ValueError):
            patrol(dict(polygon=BOX[:2]))

    def test_reverse_not_fork(self):
        self.assertFalse(forks([X,X[::-1]]))


    def plan(self, **kwargs):
        return patrol(dict(polygon=BOX,network=dict(source='owned',crs='GCJ-02',lines=[X]),**kwargs))

    def test_no_station(self):
        d=self.plan()
        self.assertFalse(d['closed'])
        self.assertEqual(d['return_m'],0)

    def test_station_in_middle(self):
        d=self.plan(start=BOX[0],station=[120.003,36.002])
        self.assertEqual(d['route'][-1][-1],(120.003,36.002))
        self.assertNotEqual(d['route'][0][0],d['route'][-1][-1])
        self.assertTrue(d['closed'])

    def test_disconnected_all_planned(self):
        d=self.owned([X,Y],False)
        self.assertEqual(sum(t['count'] for t in d['trips']),d['count'])
        self.assertAlmostEqual(sum(t['covered'] for t in d['trips']),d['total'])
        self.assertFalse(d['complete'])

    def test_branch_snap(self):
        d=self.plan(additions=[[[120.002,36.00201],[120.002,36.003]]])
        self.assertEqual(len(d['junctions']),1)
        self.assertTrue(d['complete'])

    @patch('area.api.call')
    def test_external_station(self,call):
        call.side_effect=lambda _,d: dict(line=[d['a'],d['b']])
        d=self.plan(station=[120.005,36.002])
        self.assertEqual(call.call_args.args[1]['b'],(120.005,36.002))
        self.assertTrue(d['closed'])

    @patch('area.api.call')
    def test_return_gap(self,call):
        call.side_effect=lambda _,d: dict(line=[d['a'],BOX[0]])
        d=self.plan(station=[120.005,36.002])
        self.assertFalse(d['closed'])
        self.assertNotEqual(d['route'][-1][-1],d['station'])

    @patch('area.api.call')
    def test_no_poi_fallback(self,call):
        with patch('campus_roads.campus',return_value=[]):
            with self.assertRaises(ValueError):
                patrol(dict(polygon=BOX))
        call.assert_not_called()
