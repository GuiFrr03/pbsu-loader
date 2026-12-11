using System;
using System.Collections.Generic;
using PBSLoaderCommonMultiplayer.Protocol.Visual;

namespace PBSLoaderCommonMultiplayer.Server.Visual
{
    /// <summary>
    /// Simplificação por erro quádrico (Garland e Heckbert, 1997) com colapso de meia-aresta: o vértice que some cai em cima
    /// de um vértice que fica, então posições, normais e UV continuam sendo valores originais.
    /// </summary>
    /// <remarks>
    /// A topologia é a dos vértices soldados pela posição, porque o Unity duplica vértices em costura de UV e em quina dura, e
    /// sem soldar quase toda aresta pareceria borda. Borda de verdade (aresta com um só triângulo) ganha um plano de
    /// restrição e só desliza ao longo de si mesma.
    /// </remarks>
    internal sealed class MeshSimplifier
    {
        const double BoundaryWeight = 1000;
        const double LengthTieBreak = 1e-3;
        const double MinFlipCosine = 0.2;
        const double MinBoundaryStraightCosine = 0.9;
        const int MinTriangles = 8;

        readonly MeshData _mesh;
        readonly int[] _weldOf;
        readonly List<int>[] _members;
        readonly double[] _weldPositions;
        readonly Quadric[] _quadrics;
        readonly List<int>[] _trianglesOf;
        readonly int[] _corners;
        readonly int[] _subMeshOf;
        readonly bool[] _deadTriangle;
        readonly bool[] _deadWeld;
        readonly int[] _stamp;
        readonly bool[] _boundaryWeld;
        readonly HashSet<(int, int)> _boundaryEdges = new();
        readonly Dictionary<int, int> _incidentCounts = new();
        readonly PriorityQueue<Candidate, double> _queue = new();
        int _liveTriangles;

        readonly record struct Candidate(int From, int To, int FromStamp, int ToStamp);

        /// <summary>
        /// Devolve uma malha com cerca de <paramref name="ratio"/> dos triângulos. Para antes se não houver colapso válido
        /// (sem virar triângulo nem abrir borda), então o resultado pode ficar acima do alvo.
        /// </summary>
        public static MeshData Simplify(MeshData mesh, double ratio)
        {
            if (ratio is <= 0 or > 1) throw new ArgumentOutOfRangeException(nameof(ratio));
            int triangles = mesh.TriangleCount;
            if (ratio >= 1 || triangles <= MinTriangles) return mesh;
            var simplifier = new MeshSimplifier(mesh);
            simplifier.Run(Math.Max(MinTriangles / 2, (int)Math.Ceiling(triangles * ratio)));
            return simplifier.Result();
        }

        MeshSimplifier(MeshData mesh)
        {
            _mesh = mesh;
            int vertices = mesh.VertexCount;
            _weldOf = new int[vertices];
            var welds = new Dictionary<(float, float, float), int>();
            var members = new List<List<int>>();
            for (int i = 0; i < vertices; i++)
            {
                var key = (mesh.Positions[3 * i], mesh.Positions[3 * i + 1], mesh.Positions[3 * i + 2]);
                if (!welds.TryGetValue(key, out int weld))
                {
                    weld = members.Count;
                    welds.Add(key, weld);
                    members.Add(new List<int>());
                }
                _weldOf[i] = weld;
                members[weld].Add(i);
            }
            int weldCount = members.Count;
            _members = members.ToArray();
            _weldPositions = new double[weldCount * 3];
            for (int w = 0; w < weldCount; w++)
            {
                int first = _members[w][0];
                for (int axis = 0; axis < 3; axis++) _weldPositions[3 * w + axis] = mesh.Positions[3 * first + axis];
            }

            var corners = new List<int>();
            var subMeshOf = new List<int>();
            for (int s = 0; s < mesh.SubMeshes.Count; s++)
            {
                int[] indices = mesh.SubMeshes[s];
                for (int i = 0; i < indices.Length; i += 3)
                {
                    int a = indices[i], b = indices[i + 1], c = indices[i + 2];
                    if (_weldOf[a] == _weldOf[b] || _weldOf[b] == _weldOf[c] || _weldOf[a] == _weldOf[c]) continue;
                    corners.Add(a);
                    corners.Add(b);
                    corners.Add(c);
                    subMeshOf.Add(s);
                }
            }
            _corners = corners.ToArray();
            _subMeshOf = subMeshOf.ToArray();
            _liveTriangles = _subMeshOf.Length;
            _deadTriangle = new bool[_liveTriangles];
            _deadWeld = new bool[weldCount];
            _stamp = new int[weldCount];
            _boundaryWeld = new bool[weldCount];
            _quadrics = new Quadric[weldCount];
            _trianglesOf = new List<int>[weldCount];
            for (int w = 0; w < weldCount; w++) _trianglesOf[w] = new List<int>();
            for (int t = 0; t < _liveTriangles; t++)
            {
                for (int k = 0; k < 3; k++) _trianglesOf[Weld(t, k)].Add(t);
            }
            AddFaceQuadrics();
            AddBoundaryQuadrics();
        }

        int Weld(int triangle, int corner) => _weldOf[_corners[3 * triangle + corner]];

        void AddFaceQuadrics()
        {
            for (int t = 0; t < _liveTriangles; t++)
            {
                (double nx, double ny, double nz, double length) = Normal(Weld(t, 0), Weld(t, 1), Weld(t, 2));
                if (length < 1e-12) continue;
                nx /= length;
                ny /= length;
                nz /= length;
                int p = Weld(t, 0);
                double d = -(nx * _weldPositions[3 * p] + ny * _weldPositions[3 * p + 1] + nz * _weldPositions[3 * p + 2]);
                Quadric plane = Quadric.FromPlane(nx, ny, nz, d, length * 0.5);
                for (int k = 0; k < 3; k++) _quadrics[Weld(t, k)] = _quadrics[Weld(t, k)].Add(plane);
            }
        }

        void AddBoundaryQuadrics()
        {
            var edgeTriangles = new Dictionary<(int, int), (int Count, int Triangle)>();
            for (int t = 0; t < _liveTriangles; t++)
            {
                for (int k = 0; k < 3; k++)
                {
                    (int, int) key = EdgeKey(Weld(t, k), Weld(t, (k + 1) % 3));
                    edgeTriangles[key] = edgeTriangles.TryGetValue(key, out var seen) ? (seen.Count + 1, seen.Triangle) : (1, t);
                }
            }
            foreach (KeyValuePair<(int, int), (int Count, int Triangle)> edge in edgeTriangles)
            {
                if (edge.Value.Count == 2) continue;
                (int a, int b) = edge.Key;
                _boundaryEdges.Add(edge.Key);
                _boundaryWeld[a] = _boundaryWeld[b] = true;
                int t = edge.Value.Triangle;
                (double nx, double ny, double nz, double normalLength) = Normal(Weld(t, 0), Weld(t, 1), Weld(t, 2));
                if (normalLength < 1e-12) continue;
                double ex = _weldPositions[3 * b] - _weldPositions[3 * a];
                double ey = _weldPositions[3 * b + 1] - _weldPositions[3 * a + 1];
                double ez = _weldPositions[3 * b + 2] - _weldPositions[3 * a + 2];
                double px = ey * nz - ez * ny, py = ez * nx - ex * nz, pz = ex * ny - ey * nx;
                double length = Math.Sqrt(px * px + py * py + pz * pz);
                if (length < 1e-12) continue;
                px /= length;
                py /= length;
                pz /= length;
                double d = -(px * _weldPositions[3 * a] + py * _weldPositions[3 * a + 1] + pz * _weldPositions[3 * a + 2]);
                double edgeLengthSquared = ex * ex + ey * ey + ez * ez;
                Quadric plane = Quadric.FromPlane(px, py, pz, d, BoundaryWeight * edgeLengthSquared);
                _quadrics[a] = _quadrics[a].Add(plane);
                _quadrics[b] = _quadrics[b].Add(plane);
            }
        }

        void Run(int target)
        {
            for (int t = 0; t < _subMeshOf.Length; t++)
            {
                for (int k = 0; k < 3; k++) PushBoth(Weld(t, k), Weld(t, (k + 1) % 3));
            }
            while (_liveTriangles > target && _queue.TryDequeue(out Candidate candidate, out _))
            {
                if (!IsCurrent(candidate) || !CanCollapse(candidate.From, candidate.To)) continue;
                Collapse(candidate.From, candidate.To);
            }
        }

        void PushBoth(int a, int b)
        {
            Push(a, b);
            Push(b, a);
        }

        void Push(int from, int to)
        {
            if (_boundaryWeld[from] && !_boundaryEdges.Contains(EdgeKey(from, to))) return;
            double x = _weldPositions[3 * to], y = _weldPositions[3 * to + 1], z = _weldPositions[3 * to + 2];
            double lengthSquared = Square(x - _weldPositions[3 * from]) + Square(y - _weldPositions[3 * from + 1]) + Square(z - _weldPositions[3 * from + 2]);
            // Em superfície plana todo colapso custa zero; sem desempate a fila junta tudo num vértice só e o leque deixa cada
            // passo mais caro. Aresta curta primeiro espalha os colapsos. Comprimento⁴ é a mesma unidade do erro (área × distância²).
            double cost = _quadrics[from].Add(_quadrics[to]).Evaluate(x, y, z) + LengthTieBreak * lengthSquared * lengthSquared;
            _queue.Enqueue(new Candidate(from, to, _stamp[from], _stamp[to]), cost);
        }

        bool IsCurrent(Candidate c) =>
            !_deadWeld[c.From] && !_deadWeld[c.To] && _stamp[c.From] == c.FromStamp && _stamp[c.To] == c.ToStamp;

        bool CanCollapse(int from, int to)
        {
            int shared = 0, unshared = 0;
            foreach (int t in _trianglesOf[from])
            {
                if (_deadTriangle[t]) continue;
                if (Touches(t, to)) shared++;
                else
                {
                    unshared++;
                    if (Flips(t, from, to)) return false;
                }
            }
            return shared > 0 && unshared > 0 && PreservesBoundary(from, to) && PassesLinkCondition(from, to, shared);
        }

        // Vértice de borda só desliza ao longo de uma borda quase reta; quinas e junções ficam fixas para não encolher chapas abertas.
        bool PreservesBoundary(int from, int to)
        {
            _incidentCounts.Clear();
            foreach (int t in _trianglesOf[from])
            {
                if (_deadTriangle[t]) continue;
                for (int k = 0; k < 3; k++)
                {
                    int w = Weld(t, k);
                    if (w != from) _incidentCounts[w] = _incidentCounts.TryGetValue(w, out int count) ? count + 1 : 1;
                }
            }
            int openCount = 0, nonManifoldCount = 0;
            int openOther = -1, nonManifoldOther = -1;
            bool toIsOpen = false, toIsNonManifold = false;
            foreach (KeyValuePair<int, int> pair in _incidentCounts)
            {
                if (pair.Value == 2) continue;
                if (pair.Value == 1)
                {
                    openCount++;
                    if (pair.Key == to) toIsOpen = true;
                    else openOther = pair.Key;
                }
                else
                {
                    nonManifoldCount++;
                    if (pair.Key == to) toIsNonManifold = true;
                    else nonManifoldOther = pair.Key;
                }
            }
            if (openCount == 0 && nonManifoldCount == 0) return true;
            if (openCount > 0) return toIsOpen && openCount == 2 && nonManifoldCount == 0 && IsStraightBoundary(from, to, openOther);
            return toIsNonManifold && nonManifoldCount == 2 && IsStraightBoundary(from, to, nonManifoldOther);
        }

        bool IsStraightBoundary(int from, int to, int other)
        {
            double ux = _weldPositions[3 * to] - _weldPositions[3 * from];
            double uy = _weldPositions[3 * to + 1] - _weldPositions[3 * from + 1];
            double uz = _weldPositions[3 * to + 2] - _weldPositions[3 * from + 2];
            double vx = _weldPositions[3 * other] - _weldPositions[3 * from];
            double vy = _weldPositions[3 * other + 1] - _weldPositions[3 * from + 1];
            double vz = _weldPositions[3 * other + 2] - _weldPositions[3 * from + 2];
            double uLen = Math.Sqrt(ux * ux + uy * uy + uz * uz);
            double vLen = Math.Sqrt(vx * vx + vy * vy + vz * vz);
            if (uLen < 1e-12 || vLen < 1e-12) return true;
            return (ux * vx + uy * vy + uz * vz) / (uLen * vLen) <= -MinBoundaryStraightCosine;
        }

        // Condição de ligação: os vizinhos em comum são só os vértices opostos dos triângulos que somem; mais que isso
        // dobraria a superfície sobre si mesma.
        bool PassesLinkCondition(int from, int to, int shared)
        {
            HashSet<int> common = LiveNeighbors(from);
            common.IntersectWith(LiveNeighbors(to));
            return common.Count <= shared;
        }

        bool Touches(int triangle, int weld) => Weld(triangle, 0) == weld || Weld(triangle, 1) == weld || Weld(triangle, 2) == weld;

        bool Flips(int triangle, int from, int to)
        {
            int a = Weld(triangle, 0), b = Weld(triangle, 1), c = Weld(triangle, 2);
            (double bx, double by, double bz, double before) = Normal(a, b, c);
            (double ax, double ay, double az, double after) = Normal(a == from ? to : a, b == from ? to : b, c == from ? to : c);
            if (after < 1e-12 || before < 1e-12) return true;
            return (bx * ax + by * ay + bz * az) / (before * after) < MinFlipCosine;
        }

        void Collapse(int from, int to)
        {
            List<(int, int)> boundaryEdges = BoundaryEdgesOf(from);
            var merged = new List<int>(_trianglesOf[to].Count + _trianglesOf[from].Count);
            foreach (int t in _trianglesOf[from])
            {
                if (_deadTriangle[t]) continue;
                if (Touches(t, to))
                {
                    _deadTriangle[t] = true;
                    _liveTriangles--;
                    continue;
                }
                for (int k = 0; k < 3; k++)
                {
                    int corner = 3 * t + k;
                    if (_weldOf[_corners[corner]] == from) _corners[corner] = MemberWithClosestAttributes(_corners[corner], to);
                }
                merged.Add(t);
            }
            foreach (int t in _trianglesOf[to])
            {
                if (!_deadTriangle[t]) merged.Add(t);
            }
            _trianglesOf[to] = merged;
            _trianglesOf[from] = new List<int>();
            foreach ((int a, int b) in boundaryEdges)
            {
                int other = a == from ? b : a;
                if (other != to) _boundaryEdges.Add(EdgeKey(to, other));
            }
            _quadrics[to] = _quadrics[to].Add(_quadrics[from]);
            _deadWeld[from] = true;
            _stamp[to]++;
            foreach (int neighbor in LiveNeighbors(to)) PushBoth(to, neighbor);
        }

        List<(int, int)> BoundaryEdgesOf(int weld)
        {
            var edges = new List<(int, int)>();
            if (!_boundaryWeld[weld]) return edges;
            foreach (int neighbor in LiveNeighbors(weld))
            {
                (int, int) key = EdgeKey(weld, neighbor);
                if (_boundaryEdges.Contains(key)) edges.Add(key);
            }
            return edges;
        }

        HashSet<int> LiveNeighbors(int weld)
        {
            var neighbors = new HashSet<int>();
            foreach (int t in _trianglesOf[weld])
            {
                if (_deadTriangle[t]) continue;
                for (int k = 0; k < 3; k++)
                {
                    int w = Weld(t, k);
                    if (w != weld) neighbors.Add(w);
                }
            }
            return neighbors;
        }

        int MemberWithClosestAttributes(int vertex, int weld)
        {
            int best = _members[weld][0];
            double bestDistance = double.MaxValue;
            foreach (int candidate in _members[weld])
            {
                double distance = AttributeDistance(vertex, candidate);
                if (distance >= bestDistance) continue;
                bestDistance = distance;
                best = candidate;
            }
            return best;
        }

        double AttributeDistance(int a, int b)
        {
            double distance = 0;
            if (_mesh.Uvs is float[] uvs)
            {
                for (int k = 0; k < 2; k++) distance += Square(uvs[2 * a + k] - uvs[2 * b + k]);
            }
            if (_mesh.Normals is float[] normals)
            {
                for (int k = 0; k < 3; k++) distance += 0.25 * Square(normals[3 * a + k] - normals[3 * b + k]);
            }
            return distance;
        }

        MeshData Result()
        {
            var remap = new Dictionary<int, int>();
            var subMeshes = new List<int>[_mesh.SubMeshes.Count];
            for (int s = 0; s < subMeshes.Length; s++) subMeshes[s] = new List<int>();
            for (int t = 0; t < _subMeshOf.Length; t++)
            {
                if (_deadTriangle[t]) continue;
                for (int k = 0; k < 3; k++)
                {
                    int vertex = _corners[3 * t + k];
                    if (!remap.TryGetValue(vertex, out int index)) remap.Add(vertex, index = remap.Count);
                    subMeshes[_subMeshOf[t]].Add(index);
                }
            }
            var order = new int[remap.Count];
            foreach (KeyValuePair<int, int> pair in remap) order[pair.Value] = pair.Key;
            return new MeshData(Gather(_mesh.Positions, order, 3), _mesh.Normals == null ? null : Gather(_mesh.Normals, order, 3),
                _mesh.Uvs == null ? null : Gather(_mesh.Uvs, order, 2), Array.ConvertAll(subMeshes, list => list.ToArray()));
        }

        static float[] Gather(float[] source, int[] order, int width)
        {
            var result = new float[order.Length * width];
            for (int i = 0; i < order.Length; i++) Array.Copy(source, order[i] * width, result, i * width, width);
            return result;
        }

        (double X, double Y, double Z, double Length) Normal(int a, int b, int c)
        {
            double ux = _weldPositions[3 * b] - _weldPositions[3 * a], uy = _weldPositions[3 * b + 1] - _weldPositions[3 * a + 1], uz = _weldPositions[3 * b + 2] - _weldPositions[3 * a + 2];
            double vx = _weldPositions[3 * c] - _weldPositions[3 * a], vy = _weldPositions[3 * c + 1] - _weldPositions[3 * a + 1], vz = _weldPositions[3 * c + 2] - _weldPositions[3 * a + 2];
            double x = uy * vz - uz * vy, y = uz * vx - ux * vz, z = ux * vy - uy * vx;
            return (x, y, z, Math.Sqrt(x * x + y * y + z * z));
        }

        static (int, int) EdgeKey(int a, int b) => a < b ? (a, b) : (b, a);

        static double Square(double value) => value * value;

        /// <summary>Matriz simétrica 4×4 do erro quadrático a um conjunto de planos, guardada nos 10 termos distintos.</summary>
        readonly record struct Quadric(double A, double B, double C, double D, double E, double F, double G, double H, double I, double J)
        {
            public static Quadric FromPlane(double a, double b, double c, double d, double weight) =>
                new(weight * a * a, weight * a * b, weight * a * c, weight * a * d, weight * b * b, weight * b * c, weight * b * d,
                    weight * c * c, weight * c * d, weight * d * d);

            public Quadric Add(Quadric o) => new(A + o.A, B + o.B, C + o.C, D + o.D, E + o.E, F + o.F, G + o.G, H + o.H, I + o.I, J + o.J);

            public double Evaluate(double x, double y, double z) =>
                A * x * x + 2 * B * x * y + 2 * C * x * z + 2 * D * x + E * y * y + 2 * F * y * z + 2 * G * y + H * z * z + 2 * I * z + J;
        }
    }
}
