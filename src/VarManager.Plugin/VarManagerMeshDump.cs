using System;
using System.Globalization;
using MVR.FileManagementSecure;
using UnityEngine;
using VarManager.Core.Shared;

namespace VarManager.Plugin
{
    /// <summary>
    /// The optional mesh dump (Phase 2 T2-5): writes a Person's figure mesh, vertex positions and
    /// UVs in VaM's order, to Saves/PluginData/VarManager/meshdump-&lt;uvset&gt;.json, so the desktop
    /// app can check a VaM UV set against its .dsf (vmtex mesh compare). Nothing else needs it.
    /// </summary>
    /// <remarks>
    /// Reads the character's skin mesh (DAZCharacter.skin.dazMesh). When that is a merged mesh (the
    /// figure with its grafts), the figure alone (targetMesh) is dumped, since a UV set .dsf is for
    /// the figure. Base vertices are dumped unmorphed. Same old C# as the rest of the plugin.
    /// </remarks>
    public static class VarManagerMeshDump
    {
        /// <summary>Dumps the Person's mesh; returns the file written, or null after logging why not.</summary>
        public static string Dump(Atom person)
        {
            if (person == null)
            {
                SuperController.LogMessage("Var Manager: select the Person whose mesh to dump.");
                return null;
            }
            var selector = person.GetStorableByID("geometry") as DAZCharacterSelector;
            var character = selector == null ? null : selector.selectedCharacter;
            var skin = character == null ? null : character.skin;
            DAZMesh mesh = skin == null ? null : skin.dazMesh;
            if (mesh == null)
            {
                SuperController.LogMessage("Var Manager: " + person.uid + " has no loaded character mesh yet; wait for the character to load and try again.");
                return null;
            }
            var meshName = "dazMesh";
            var merged = mesh as DAZMergedMesh;
            if (merged != null && merged.targetMesh != null)
            {
                mesh = merged.targetMesh;
                meshName = "targetMesh";
            }

            try
            {
                var baseVertices = mesh.baseVertices;
                var uv = mesh.UV;
                if (baseVertices == null || uv == null)
                {
                    SuperController.LogMessage("Var Manager: " + person.uid + "'s mesh has no vertices or UVs yet; try again once it has loaded.");
                    return null;
                }
                var baseCount = Math.Min(mesh.numBaseVertices, baseVertices.Length);
                var positions = new float[3 * baseCount];
                for (var i = 0; i < baseCount; i++)
                {
                    positions[3 * i] = baseVertices[i].x;
                    positions[3 * i + 1] = baseVertices[i].y;
                    positions[3 * i + 2] = baseVertices[i].z;
                }
                var uvs = new float[2 * uv.Length];
                for (var i = 0; i < uv.Length; i++)
                {
                    uvs[2 * i] = uv[i].x;
                    uvs[2 * i + 1] = uv[i].y;
                }
                var map = mesh.baseVerticesToUVVertices;
                int[] fromVerts = null, toVerts = null;
                if (map != null)
                {
                    fromVerts = new int[map.Length];
                    toVerts = new int[map.Length];
                    for (var i = 0; i < map.Length; i++)
                    {
                        fromVerts[i] = map[i] == null ? -1 : map[i].fromvert;
                        toVerts[i] = map[i] == null ? -1 : map[i].tovert;
                    }
                }

                var dump = new MeshDumpData
                {
                    Atom = person.uid,
                    Character = character.displayName,
                    UvSet = character.UVname,
                    Mesh = meshName,
                    DumpedAt = DateTimeOffset.Now.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture),
                    BaseVertexCount = baseCount,
                    Positions = positions,
                    Uvs = uvs,
                    UvBaseVertex = MeshDump.UvBaseVertices(baseCount, uv.Length, fromVerts, toVerts, mesh.uvVertToBaseVert),
                };
                var name = string.IsNullOrEmpty(character.UVname) ? character.displayName : character.UVname;
                var path = MeshDump.PathFor(name);
                FileManagerSecure.CreateDirectory(PluginQueue.Folder);
                FileManagerSecure.WriteAllText(path, MeshDump.ToJson(dump));
                SuperController.LogMessage("Var Manager: wrote " + path + " (" + baseCount + " vertices, " + uv.Length + " UVs, "
                    + (character.displayName ?? "?") + ", UV set " + (character.UVname ?? "?") + ").");
                return path;
            }
            catch (Exception e)
            {
                SuperController.LogError("Var Manager: couldn't dump " + person.uid + "'s mesh: " + e);
                return null;
            }
        }
    }
}
