using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace ImmPlayer.Authoring
{
    /// <summary>A prepared model for one creation or for reversible swaps on one layer.
    /// Queue and dispose on the authoring thread. Preparation does not access the document.</summary>
    public sealed class ImmReferenceMesh : SafeHandle
    {
#if UNITY_IOS && !UNITY_EDITOR
        private const string Library = "__Internal";
#else
        private const string Library = "ImmUnityPlugin";
#endif
        private const int MaxVertices = 1000000, MaxTriangles = 2000000;

        [DllImport(Library)]
        private static extern int ImmAuthoring_GetModelInfo(int doc, int layer, out ulong version, out ulong bytes,
            out int vertices, out int faces);
        [DllImport(Library)]
        private static extern int ImmAuthoring_PrepareModel([In] float[] xyzRgba, uint count, [In] int[] indices,
            uint triangles, out IntPtr handle);
        [DllImport(Library)]
        private static extern int ImmAuthoring_QueueModelLayer(int doc, int parent, int index, byte[] name,
            uint length, IntPtr handle, out int id);
        [DllImport(Library)]
        private static extern int ImmAuthoring_QueueModelSwap(int doc, int layer, ulong version, IntPtr handle);
        [DllImport(Library)]
        private static extern void ImmAuthoring_ReleaseModel(IntPtr handle);

        private ImmReferenceMesh(IntPtr value) : base(IntPtr.Zero, true) => SetHandle(value);
        public override bool IsInvalid => handle == IntPtr.Zero;
        protected override bool ReleaseHandle()
        {
            ImmAuthoring_ReleaseModel(handle);
            return true;
        }

        public static int GetInfo(int document, int layer, out ulong version, out ulong bytes, out int vertices, out int faces)
        {
            version = bytes = 0;
            vertices = faces = 0;
            try { return ImmAuthoring_GetModelInfo(document, layer, out version, out bytes, out vertices, out faces); }
            catch (EntryPointNotFoundException) { return -3; }
        }

        /// <summary>Interleaved XYZ metres and RGBA [0,1] in IMM coordinates, zero-based triangle indices.</summary>
        public static int Prepare(float[] xyzRgba, int[] indices, out ImmReferenceMesh mesh)
        {
            mesh = null;
            if (xyzRgba == null || xyzRgba.Length % 7 != 0 || indices == null || indices.Length % 3 != 0) return -2;
            try
            {
                int code = ImmAuthoring_PrepareModel(xyzRgba, (uint)(xyzRgba.Length / 7), indices,
                    (uint)(indices.Length / 3), out var value);
                if (code == 0) mesh = new ImmReferenceMesh(value);
                return code;
            }
            catch (EntryPointNotFoundException) { return -3; }
        }

        public int QueueLayer(int document, int parent, string name, out int layer, int index = -1)
        {
            layer = -1;
            if (IsClosed || IsInvalid || string.IsNullOrWhiteSpace(name) || name.IndexOf('\0') >= 0 || index < -1)
                return -2;
            var utf8 = Encoding.UTF8.GetBytes(name);
            try { return ImmAuthoring_QueueModelLayer(document, parent, index, utf8, (uint)utf8.Length, handle, out layer); }
            finally { GC.KeepAlive(this); }
        }

        public int QueueSwap(int document, int layer, ulong version)
        {
            if (IsClosed || IsInvalid) return -2;
            try { return ImmAuthoring_QueueModelSwap(document, layer, version, handle); }
            finally { GC.KeepAlive(this); }
        }

        /// <summary>Read a single OBJ reference in its original right-handed coordinate system.
        /// Accepts optional per-vertex RGB(A). Material and texture files are never opened.</summary>
        public static int ReadObj(string path, float metresPerUnit, out ImmReferenceMesh mesh)
        {
            mesh = null;
            if (!(metresPerUnit > 0) || float.IsInfinity(metresPerUnit)) return -2;
            using var file = File.OpenRead(path);
            if (file.Length > 32L * 1024 * 1024) throw new InvalidDataException("OBJ exceeds 32 MiB.");
            using var input = new StreamReader(file);
            var vertices = new List<float>();
            var triangles = new List<int>();
            Span<float> values = stackalloc float[7];
            int lineNumber = 0;
            while (input.ReadLine() is string line)
            {
                ++lineNumber;
                var rest = line.AsSpan();
                int comment = rest.IndexOf('#');
                if (comment >= 0) rest = rest.Slice(0, comment);
                var tag = Next(ref rest);
                if (tag.Length != 1) continue;
                if (tag[0] == 'v')
                {
                    if (vertices.Count / 7 >= MaxVertices) throw new InvalidDataException("OBJ exceeds one million vertices.");
                    int n = 0;
                    while (true)
                    {
                        var word = Next(ref rest);
                        if (word.IsEmpty) break;
                        if (n == values.Length || !float.TryParse(word, NumberStyles.Float, CultureInfo.InvariantCulture,
                            out float value) || float.IsNaN(value) || float.IsInfinity(value))
                            throw new InvalidDataException($"Invalid OBJ vertex on line {lineNumber}.");
                        values[n++] = value;
                    }
                    if (n != 3 && n != 4 && n != 6 && n != 7)
                        throw new InvalidDataException($"Invalid OBJ vertex on line {lineNumber}.");
                    for (int j = 0; j < 3; ++j) vertices.Add(values[j] * metresPerUnit);
                    for (int j = 3; j < 6; ++j) vertices.Add(n >= 6 ? Math.Clamp(values[j], 0f, 1f) : .8f);
                    vertices.Add(n == 7 ? Math.Clamp(values[6], 0f, 1f) : 1f);
                }
                else if (tag[0] == 'f')
                {
                    int first = 0, last = 0, corners = 0;
                    while (true)
                    {
                        var word = Next(ref rest);
                        if (word.IsEmpty) break;
                        int slash = word.IndexOf('/');
                        if (slash >= 0) word = word.Slice(0, slash);
                        int count = vertices.Count / 7;
                        if (!int.TryParse(word, NumberStyles.Integer, CultureInfo.InvariantCulture, out int index) ||
                            index == 0 || index > count || index < -count)
                            throw new InvalidDataException($"Invalid OBJ face index on line {lineNumber}.");
                        index = index < 0 ? count + index : index - 1;
                        if (corners == 0) first = index;
                        if (++corners >= 3)
                        {
                            if (triangles.Count / 3 >= MaxTriangles) throw new InvalidDataException("OBJ exceeds two million triangles.");
                            triangles.Add(first);
                            triangles.Add(last);
                            triangles.Add(index);
                        }
                        last = index;
                    }
                    if (corners < 3) throw new InvalidDataException($"Incomplete OBJ face on line {lineNumber}.");
                }
            }
            if (triangles.Count == 0) throw new InvalidDataException("No OBJ faces found.");
            return Prepare(vertices.ToArray(), triangles.ToArray(), out mesh);
        }

        private static ReadOnlySpan<char> Next(ref ReadOnlySpan<char> rest)
        {
            rest = rest.TrimStart();
            int length = 0;
            while (length < rest.Length && !char.IsWhiteSpace(rest[length])) ++length;
            var word = rest.Slice(0, length);
            rest = rest.Slice(length);
            return word;
        }
    }
}
