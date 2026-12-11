using System;
using System.Collections.Generic;
using System.Globalization;
using MVR.FileManagementSecure;
using UnityEngine;
using VarManager.Core.Shared;

namespace VarManager.Plugin
{
    /// <summary>
    /// The optional mesh dumps. T2-5: writes a Person's figure mesh, vertex positions and UVs in
    /// VaM's order, to Saves/PluginData/VarManager/meshdump-&lt;uvset&gt;.json, so the desktop app can
    /// check a VaM UV set against its .dsf (vmtex mesh compare). T11-8e: writes the character's
    /// graft (the female genitals mesh) with its polygons, materials and welds to
    /// meshdump-graft-&lt;uvset&gt;.json, plus a survey of every DAZ mesh on the Person, so the desktop
    /// app can compare the graft's UV islands with the genitals template (vmtex mesh graft-compare).
    /// Nothing else needs either.
    /// </summary>
    /// <remarks>
    /// Reads the character's skin mesh (DAZCharacter.skin.dazMesh). When that is a merged mesh (the
    /// figure with its grafts), the figure alone (targetMesh) is the T2-5 dump, since a UV set .dsf
    /// is for the figure; graftMesh and graft2Mesh are the grafts. Base vertices are dumped
    /// unmorphed. Same old C# as the rest of the plugin.
    /// </remarks>
    public static class VarManagerMeshDump
    {
        /// <summary>Dumps the Person's mesh; returns the file written, or null after logging why not.</summary>
        public static string Dump(Atom person)
        {
            DAZCharacter character;
            var mesh = SkinMesh(person, out character);
            if (mesh == null)
                return null;
            var meshName = "dazMesh";
            var merged = mesh as DAZMergedMesh;
            if (merged != null && merged.targetMesh != null)
            {
                mesh = merged.targetMesh;
                meshName = "targetMesh";
            }

            try
            {
                var dump = Read(person, character, mesh, meshName, false);
                if (dump == null)
                    return null;
                var path = MeshDump.PathFor(FileStem(character));
                FileManagerSecure.CreateDirectory(PluginQueue.Folder);
                FileManagerSecure.WriteAllText(path, MeshDump.ToJson(dump));
                SuperController.LogMessage("Var Manager: wrote " + path + " (" + dump.BaseVertexCount + " vertices, " + (dump.Uvs.Length / 2) + " UVs, "
                    + (character.displayName ?? "?") + ", UV set " + (character.UVname ?? "?") + ").");
                return path;
            }
            catch (Exception e)
            {
                SuperController.LogError("Var Manager: couldn't dump " + person.uid + "'s mesh: " + e);
                return null;
            }
        }

        /// <summary>
        /// T11-8e: writes the survey of the Person's DAZ meshes and a dump of each graft found
        /// (graftMesh and graft2Mesh of the character's merged mesh). Returns the number of grafts
        /// dumped; logs what it wrote or why not.
        /// </summary>
        public static int DumpGraft(Atom person)
        {
            DAZCharacter character;
            var skin = SkinMesh(person, out character);
            if (skin == null)
                return 0;
            var stem = FileStem(character);
            var dumped = 0;
            try
            {
                var merged = skin as DAZMergedMesh;
                var survey = new List<MeshSurveyEntry>();
                var seen = new List<DAZMesh>();
                Survey(survey, seen, skin, "dazMesh");
                if (merged != null)
                {
                    Survey(survey, seen, merged.targetMesh, "targetMesh");
                    Survey(survey, seen, merged.graftMesh, "graftMesh");
                    Survey(survey, seen, merged.graft2Mesh, "graft2Mesh");
                }
                foreach (var component in person.GetComponentsInChildren<DAZMesh>(true))
                    Survey(survey, seen, component, "component");
                FileManagerSecure.CreateDirectory(PluginQueue.Folder);
                var surveyPath = MeshDump.SurveyPathFor(stem);
                FileManagerSecure.WriteAllText(surveyPath, MeshDump.SurveyToJson(person.uid, character.displayName, character.UVname, Now(), survey));
                SuperController.LogMessage("Var Manager: wrote " + surveyPath + " (" + survey.Count + " DAZ meshes on " + person.uid + ").");

                if (merged == null)
                {
                    SuperController.LogMessage("Var Manager: " + person.uid + "'s character mesh isn't a merged mesh, so it has no graft; the survey lists the meshes found.");
                    return 0;
                }
                dumped += WriteGraft(person, character, merged.graftMesh, "graftMesh", "graft-" + stem, merged.targetMesh);
                dumped += WriteGraft(person, character, merged.graft2Mesh, "graft2Mesh", "graft2-" + stem, merged.targetMesh);
                if (dumped == 0)
                    SuperController.LogMessage("Var Manager: " + person.uid + "'s character has no graft mesh loaded; the survey lists the meshes found.");
            }
            catch (Exception e)
            {
                SuperController.LogError("Var Manager: couldn't dump " + person.uid + "'s graft: " + e);
            }
            return dumped;
        }

        private static int WriteGraft(Atom person, DAZCharacter character, DAZMesh graft, string meshName, string fileName, DAZMesh body)
        {
            if (graft == null)
                return 0;
            var dump = Read(person, character, graft, meshName, true);
            if (dump == null)
                return 0;
            var graftTo = graft.graftTo != null ? graft.graftTo : body;
            dump.GraftToBaseVertexCount = graftTo == null ? 0 : graftTo.numBaseVertices;
            var path = MeshDump.PathFor(fileName);
            FileManagerSecure.WriteAllText(path, MeshDump.ToJson(dump));
            SuperController.LogMessage("Var Manager: wrote " + path + " (" + meshName + ": " + dump.BaseVertexCount + " vertices, "
                + (dump.Polygons == null ? 0 : dump.Polygons.Length) + " polygons, " + (dump.Welds == null ? 0 : dump.Welds.Length / 2) + " welds, materials "
                + (dump.MaterialNames == null ? "?" : string.Join(", ", dump.MaterialNames)) + ").");
            return 1;
        }

        /// <summary>The Person's character skin mesh, or null after logging why not.</summary>
        private static DAZMesh SkinMesh(Atom person, out DAZCharacter character)
        {
            character = null;
            if (person == null)
            {
                SuperController.LogMessage("Var Manager: select the Person whose mesh to dump.");
                return null;
            }
            var selector = person.GetStorableByID("geometry") as DAZCharacterSelector;
            character = selector == null ? null : selector.selectedCharacter;
            var skin = character == null ? null : character.skin;
            var mesh = skin == null ? null : skin.dazMesh;
            if (mesh == null)
                SuperController.LogMessage("Var Manager: " + person.uid + " has no loaded character mesh yet; wait for the character to load and try again.");
            return mesh;
        }

        private static string FileStem(DAZCharacter character)
        {
            return string.IsNullOrEmpty(character.UVname) ? character.displayName : character.UVname;
        }

        private static string Now()
        {
            return DateTimeOffset.Now.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture);
        }

        /// <summary>The mesh as a dump; with <paramref name="full"/> also its polygons, materials and welds. Null after logging.</summary>
        private static MeshDumpData Read(Atom person, DAZCharacter character, DAZMesh mesh, string meshName, bool full)
        {
            var baseVertices = mesh.baseVertices;
            var uv = mesh.UV;
            if (baseVertices == null || uv == null)
            {
                SuperController.LogMessage("Var Manager: " + person.uid + "'s " + meshName + " has no vertices or UVs yet; try again once it has loaded.");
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
                DumpedAt = Now(),
                BaseVertexCount = baseCount,
                Positions = positions,
                Uvs = uvs,
                UvBaseVertex = MeshDump.UvBaseVertices(baseCount, uv.Length, fromVerts, toVerts, mesh.uvVertToBaseVert),
            };
            if (!full)
                return dump;

            dump.MaterialNames = mesh.materialNames;
            // UVPolyList's corners are UV vertices; basePolyList's are base vertices, which are also
            // the first UV vertices, so it still draws the islands (only the seams are lost).
            var polys = mesh.UVPolyList;
            if (polys == null)
                polys = mesh.basePolyList;
            if (polys != null)
            {
                dump.Polygons = new int[polys.Length][];
                dump.PolygonMaterial = new int[polys.Length];
                for (var i = 0; i < polys.Length; i++)
                {
                    dump.Polygons[i] = polys[i] == null || polys[i].vertices == null ? new int[0] : polys[i].vertices;
                    dump.PolygonMaterial[i] = polys[i] == null ? -1 : polys[i].materialNum;
                }
            }
            var graft = mesh.meshGraft;
            if (graft != null)
            {
                var pairs = graft.vertexPairs;
                if (pairs != null)
                {
                    dump.Welds = new int[2 * pairs.Length];
                    for (var i = 0; i < pairs.Length; i++)
                    {
                        dump.Welds[2 * i] = pairs[i] == null ? -1 : pairs[i].vertexNum;
                        dump.Welds[2 * i + 1] = pairs[i] == null ? -1 : pairs[i].graftToVertexNum;
                    }
                }
                dump.HiddenPolygons = graft.hiddenPolys;
            }
            return dump;
        }

        private static void Survey(List<MeshSurveyEntry> survey, List<DAZMesh> seen, DAZMesh mesh, string role)
        {
            if (mesh == null || seen.Contains(mesh))
                return;
            seen.Add(mesh);
            // One odd mesh (unloaded, destroyed) must not stop the survey or the graft dump after it.
            try
            {
                var polys = mesh.UVPolyList;
                var graft = mesh.meshGraft;
                survey.Add(new MeshSurveyEntry
                {
                    Path = mesh.gameObject == null ? mesh.name : mesh.gameObject.name,
                    Type = mesh is DAZMergedMesh ? "DAZMergedMesh" : "DAZMesh",
                    Role = role,
                    BaseVertexCount = mesh.numBaseVertices,
                    UvVertexCount = mesh.numUVVertices,
                    PolygonCount = polys == null ? 0 : polys.Length,
                    WeldCount = graft == null || graft.vertexPairs == null ? 0 : graft.vertexPairs.Length,
                    GraftTo = mesh.graftTo == null ? null : (mesh.graftTo.gameObject == null ? mesh.graftTo.name : mesh.graftTo.gameObject.name),
                    MaterialNames = mesh.materialNames,
                });
            }
            catch (Exception e)
            {
                SuperController.LogMessage("Var Manager: skipped a " + role + " mesh in the survey: " + e.Message);
            }
        }
    }
}
