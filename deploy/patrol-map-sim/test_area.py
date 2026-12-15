import unittest
from unittest.mock import patch
from area import patrol, forks

BOX=[[120,36],[120.004,36],[120.004,36.004],[120,36.004]]
X=[[119.999,36.002],[120.005,36.002]]
Y=[[120.002,35.999],[120.002,36.005]]

class TestArea(unittest.TestCase):
    def owned(self,lines,flat=True):
        return patrol(dict(polygon=BOX,network=dict(source='owned',crs='GCJ-02',at_grade=flat,lines=lines)))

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

    @patch('area.api.call')
    def test_boundary(self,call):
        call.side_effect=lambda _,d:dict(line=[d['a'],[120.01,36],d['b']])
        r=patrol(dict(polygon=BOX,stops=BOX[:3]))
        self.assertFalse(r['closed'])
        self.assertEqual(len(r['outside']),3)

    @patch('area.api.call')
    def test_disjoint(self,call):
        call.side_effect=lambda _,d:dict(line=[d['a'],[120.002,36.002]])
        r=patrol(dict(polygon=BOX,stops=BOX[:3]))
        self.assertFalse(r['closed'])
        self.assertGreater(r['gap'],2)


    def test_short_return(self):
        d=self.owned([X])
        self.assertEqual(d['return_index'],1)
        self.assertAlmostEqual(d['return_m'],d['total'])
        self.assertEqual(d['route'][-1][-1],d['route'][0][0])

    @patch('area.api.call')
    def test_return_uses_snapped_points(self,call):
        a,b=(120.001,36.001),(120.003,36.003)
        call.side_effect=[dict(line=[a,b]),dict(line=[b,a])]
        r=patrol(dict(polygon=BOX,stops=BOX[:2]))
        self.assertTrue(r['closed'])
        self.assertEqual(call.call_args.args[1],dict(a=b,b=a))
