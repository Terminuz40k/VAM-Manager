using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace VarManager.Core.Shared
{
    /// <summary>
    /// What the plugin's optional mesh dump (Phase 2 T2-5) holds: a live Person's mesh, with the
    /// vertex positions and the UVs in VaM's own order. The desktop app compares it with a .dsf UV
    /// set (vmtex mesh compare).
    /// </summary>
    /// <remarks>
    /// VaM splits a vertex on a UV seam into several "UV vertices": the first
    /// <see cref="BaseVertexCount"/> UV vertices are the base vertices themselves, every one after
    /// that is a copy of a base vertex with its own UV. <see cref="UvBaseVertex"/> says which.
    /// </remarks>
    public class MeshDumpData
    {
        /// <summary>The Person atom's uid.</summary>
        public string Atom;

        /// <summary>The character's display name (the Character list in VaM).</summary>
        public string Character;

        /// <summary>The character's UV set name as VaM knows it (DAZCharacter.UVname).</summary>
        public string UvSet;

        /// <summary>Which mesh was dumped: "targetMesh" (the figure without its grafts) or "dazMesh".</summary>
        public string Mesh;

        /// <summary>When the dump was made, ISO 8601.</summary>
        public string DumpedAt;

        /// <summary>The number of base vertices: <see cref="Positions"/> holds three values for each.</summary>
        public int BaseVertexCount;

        /// <summary>Base vertex positions as VaM holds them (Unity units and axes), x, y, z interleaved.</summary>
        public float[] Positions;

        /// <summary>U, v of every UV vertex, interleaved.</summary>
        public float[] Uvs;

        /// <summary>The base vertex of every UV vertex; -1 where VaM gave none.</summary>
        public int[] UvBaseVertex;
    }

    /// <summary>
    /// The mesh dump file the plugin writes to Saves/PluginData/VarManager/meshdump-&lt;uvset&gt;.json
    /// (docs/bridge.md). Plugin-compatible: pure functions over arrays and text, C# 7.3.
    /// </summary>
    public static class MeshDump
    {
        public const int SchemaVersion = 1;
        public const string FilePrefix = "meshdump-";

        /// <summary>The dump's path for a UV set name: meshdump-&lt;name&gt;.json in the bridge folder.</summary>
        public static string PathFor(string uvSet)
        {
            return PluginQueue.Folder + "/" + FilePrefix + SafeName(uvSet) + ".json";
        }

        /// <summary>
        /// A file-name-safe version of a name: ASCII letters, digits, '-' and '_' kept, every other
        /// character becomes '_'. "unknown" for an empty name.
        /// </summary>
        public static string SafeName(string name)
        {
            if (string.IsNullOrEmpty(name))
                return "unknown";
            var text = new StringBuilder(name.Length);
            foreach (var c in name)
            {
                var keep = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '-' || c == '_';
                text.Append(keep ? c : '_');
            }
            return text.ToString();
        }

        /// <summary>
        /// The base vertex of every UV vertex. The first <paramref name="baseCount"/> are themselves;
        /// the rest come from VaM's seam map (<paramref name="fromVertex"/>[i] split into
        /// <paramref name="toVertex"/>[i]) and, where that has no entry, from
        /// <paramref name="uvToBase"/>. -1 where neither knows.
        /// </summary>
        public static int[] UvBaseVertices(int baseCount, int uvCount, int[] fromVertex, int[] toVertex, IDictionary<int, int> uvToBase)
        {
            var result = new int[Math.Max(uvCount, 0)];
            for (var i = 0; i < result.Length; i++)
                result[i] = i < baseCount ? i : -1;
            if (fromVertex != null && toVertex != null)
            {
                var n = Math.Min(fromVertex.Length, toVertex.Length);
                for (var i = 0; i < n; i++)
                {
                    var to = toVertex[i];
                    if (to >= baseCount && to < result.Length)
                        result[to] = fromVertex[i];
                }
            }
            if (uvToBase != null)
            {
                foreach (var pair in uvToBase)
                {
                    if (pair.Key >= baseCount && pair.Key < result.Length && result[pair.Key] < 0)
                        result[pair.Key] = pair.Value;
                }
            }
            return result;
        }

        /// <summary>The dump as JSON text. Floats are written so they read back exactly.</summary>
        public static string ToJson(MeshDumpData dump)
        {
            if (dump == null)
                throw new ArgumentNullException("dump");
            var positions = dump.Positions ?? new float[0];
            var uvs = dump.Uvs ?? new float[0];
            var bases = dump.UvBaseVertex ?? new int[0];
            var text = new StringBuilder(64 + 12 * (positions.Length + uvs.Length) + 7 * bases.Length);
            text.Append("{\n  \"schemaVersion\": ").Append(SchemaVersion.ToString(CultureInfo.InvariantCulture));
            text.Append(",\n  \"app\": \"Var Manager plugin\"");
            Field(text, "dumpedAt", dump.DumpedAt);
            Field(text, "atom", dump.Atom);
            Field(text, "character", dump.Character);
            Field(text, "uvSet", dump.UvSet);
            Field(text, "mesh", dump.Mesh);
            text.Append(",\n  \"units\": \"unity\"");
            text.Append(",\n  \"baseVertexCount\": ").Append(dump.BaseVertexCount.ToString(CultureInfo.InvariantCulture));
            text.Append(",\n  \"uvVertexCount\": ").Append((uvs.Length / 2).ToString(CultureInfo.InvariantCulture));
            text.Append(",\n  \"positions\": [");
            for (var i = 0; i < positions.Length; i++)
            {
                text.Append(i == 0 ? "" : (i % 3 == 0 ? ",\n    " : ", "));
                text.Append(positions[i].ToString("R", CultureInfo.InvariantCulture));
            }
            text.Append("],\n  \"uvs\": [");
            for (var i = 0; i < uvs.Length; i++)
            {
                text.Append(i == 0 ? "" : (i % 2 == 0 ? ",\n    " : ", "));
                text.Append(uvs[i].ToString("R", CultureInfo.InvariantCulture));
            }
            text.Append("],\n  \"uvBaseVertex\": [");
            for (var i = 0; i < bases.Length; i++)
            {
                text.Append(i == 0 ? "" : (i % 16 == 0 ? ",\n    " : ", "));
                text.Append(bases[i].ToString(CultureInfo.InvariantCulture));
            }
            text.Append("]\n}\n");
            return text.ToString();
        }

        private static void Field(StringBuilder text, string name, string value)
        {
            text.Append(",\n  \"").Append(name).Append("\": ");
            if (value == null)
            {
                text.Append("null");
                return;
            }
            text.Append('"');
            foreach (var c in value)
            {
                if (c == '"' || c == '\\')
                    text.Append('\\').Append(c);
                else if (c < ' ' || c > '~')
                    text.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                else
                    text.Append(c);
            }
            text.Append('"');
        }
    }
}
