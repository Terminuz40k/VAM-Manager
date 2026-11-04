using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace VarManager.Core.Shared
{
    /// <summary>One request from the plugin to the desktop app (docs/bridge.md, "queue.json").</summary>
    public sealed class PluginRequest
    {
        public string Id;
        public string Type;

        /// <summary>A full name (Creator.Package.12), or Creator.Package for tags, favorites and ratings.</summary>
        public string Package;

        public string Tag;
        public bool? Favorite;
        public int? Rating;
        public List<string> Dependencies = new List<string>();

        /// <summary>ISO 8601 with offset, as the desktop app sorts by it.</summary>
        public string CreatedAt;
    }

    /// <summary>What the desktop app did with a request (docs/bridge.md, "queue-done.json").</summary>
    public sealed class PluginOutcome
    {
        public string Outcome;
        public string Message;
    }

    /// <summary>
    /// The plugin's side of the queue (P2-3, P6-2): it owns queue.json, adding requests and pruning the
    /// ones the desktop app reports done in queue-done.json, which only the desktop app writes. Requests
    /// for user data (tags, favorites, ratings) show on the looks at once, before the desktop app has
    /// applied them.
    /// </summary>
    /// <remarks>Plugin-compatible: pure logic over JSON text, C# 7.3. The plugin reads and writes the files.</remarks>
    public static class PluginQueue
    {
        public const int SchemaVersion = 1;
        public const string Folder = "Saves/PluginData/VarManager";
        public const string QueuePath = Folder + "/queue.json";
        public const string DonePath = Folder + "/queue-done.json";

        // Request types, as BridgeQueue reads them.
        public const string Debloat = "debloat";
        public const string RestoreFromArchive = "restoreFromArchive";
        public const string Strip = "strip";
        public const string AddTag = "addTag";
        public const string RemoveTag = "removeTag";
        public const string FavoriteType = "favorite";
        public const string RatingType = "rating";

        public static PluginRequest NewRequest(string type, string package, DateTimeOffset now)
        {
            return new PluginRequest
            {
                Id = Guid.NewGuid().ToString("N"),
                Type = type,
                Package = package,
                CreatedAt = now.ToString("yyyy-MM-ddTHH:mm:ss.fffzzz", CultureInfo.InvariantCulture),
            };
        }

        /// <summary>
        /// queue.json with <paramref name="request"/> added. <paramref name="existing"/> may be null or
        /// empty for a first request; an unreadable file throws <see cref="FormatException"/> rather than
        /// being overwritten, so no request is lost.
        /// </summary>
        public static string Append(string existing, PluginRequest request)
        {
            var queue = Read(existing);
            ((List<object>)queue["actions"]).Add(ToJson(request));
            return JsonLite.Write(queue);
        }

        /// <summary>queue.json without the requests queue-done.json reports, so the file doesn't grow forever.</summary>
        public static string Prune(string existing, string doneJson)
        {
            var queue = Read(existing);
            var done = Outcomes(doneJson);
            var kept = ((List<object>)queue["actions"]).Where(a => !done.ContainsKey(IdOf(a))).ToList();
            queue["actions"] = kept;
            return JsonLite.Write(queue);
        }

        /// <summary>The requests in queue.json the desktop app hasn't dealt with yet, oldest first.</summary>
        public static List<PluginRequest> Pending(string queueJson, string doneJson)
        {
            Dictionary<string, object> queue;
            try
            {
                queue = Read(queueJson);
            }
            catch (FormatException)
            {
                return new List<PluginRequest>();
            }
            var done = Outcomes(doneJson);
            return ((List<object>)queue["actions"]).OfType<Dictionary<string, object>>()
                .Select(FromJson)
                .Where(r => !string.IsNullOrEmpty(r.Id) && !done.ContainsKey(r.Id))
                .OrderBy(r => r.CreatedAt ?? "", StringComparer.Ordinal)
                .ToList();
        }

        /// <summary>What became of each request, by id; empty when queue-done.json is missing or unreadable.</summary>
        public static Dictionary<string, PluginOutcome> Outcomes(string doneJson)
        {
            var result = new Dictionary<string, PluginOutcome>(StringComparer.Ordinal);
            if (string.IsNullOrEmpty(doneJson))
                return result;
            Dictionary<string, object> done;
            try
            {
                done = JsonLite.Parse(doneJson) as Dictionary<string, object>;
            }
            catch (FormatException)
            {
                return result;
            }
            object list;
            if (done == null || !done.TryGetValue("done", out list) || !(list is List<object>))
                return result;
            foreach (var item in ((List<object>)list).OfType<Dictionary<string, object>>())
            {
                var id = Text(item, "id");
                if (!string.IsNullOrEmpty(id))
                    result[id] = new PluginOutcome { Outcome = Text(item, "outcome"), Message = Text(item, "message") };
            }
            return result;
        }

        /// <summary>
        /// Shows pending tag, favorite and rating requests on the looks they name, as if applied, so a
        /// change made in VaM shows at once. Later requests win, as the desktop app applies them in order.
        /// </summary>
        public static void ShowPending(PluginIndex index, IEnumerable<PluginRequest> pending)
        {
            if (index == null)
                return;
            foreach (var request in pending)
            {
                foreach (var look in index.Looks.Where(l => Names(l, request.Package)))
                {
                    if (request.Type == FavoriteType && request.Favorite.HasValue)
                        look.Favorite = request.Favorite.Value;
                    else if (request.Type == RatingType && request.Rating.HasValue)
                        look.Rating = Math.Max(0, Math.Min(5, request.Rating.Value));
                    else if (request.Type == AddTag && !string.IsNullOrEmpty(request.Tag) && !look.Tags.Any(t => Same(t, request.Tag)))
                        look.Tags.Add(request.Tag.Trim());
                    else if (request.Type == RemoveTag && !string.IsNullOrEmpty(request.Tag))
                        look.Tags.RemoveAll(t => Same(t, request.Tag));
                }
            }
        }

        private static bool Names(PluginLook look, string package)
        {
            return Same(look.PackageId, package) || Same(look.FullName, package);
        }

        private static Dictionary<string, object> Read(string queueJson)
        {
            Dictionary<string, object> queue;
            if (string.IsNullOrEmpty(queueJson) || queueJson.Trim().Length == 0)
            {
                queue = new Dictionary<string, object>();
            }
            else
            {
                queue = JsonLite.Parse(queueJson) as Dictionary<string, object>;
                if (queue == null)
                    throw new FormatException("queue.json isn't a JSON object.");
            }
            object actions;
            if (!queue.TryGetValue("actions", out actions) || !(actions is List<object>))
                queue["actions"] = new List<object>();
            if (!queue.ContainsKey("schemaVersion"))
            {
                // Keep schemaVersion first, as the desktop app writes its files.
                var ordered = new Dictionary<string, object> { { "schemaVersion", SchemaVersion } };
                foreach (var pair in queue)
                    ordered[pair.Key] = pair.Value;
                queue = ordered;
            }
            return queue;
        }

        private static Dictionary<string, object> ToJson(PluginRequest r)
        {
            var o = new Dictionary<string, object>();
            o["id"] = r.Id;
            o["type"] = r.Type;
            o["package"] = r.Package;
            if (r.Tag != null)
                o["tag"] = r.Tag;
            if (r.Favorite.HasValue)
                o["favorite"] = r.Favorite.Value;
            if (r.Rating.HasValue)
                o["rating"] = r.Rating.Value;
            if (r.Dependencies != null && r.Dependencies.Count > 0)
                o["dependencies"] = r.Dependencies.Cast<object>().ToList();
            if (r.CreatedAt != null)
                o["createdAt"] = r.CreatedAt;
            return o;
        }

        private static PluginRequest FromJson(Dictionary<string, object> o)
        {
            object deps;
            var request = new PluginRequest
            {
                Id = Text(o, "id"),
                Type = Text(o, "type"),
                Package = Text(o, "package"),
                Tag = Text(o, "tag"),
                CreatedAt = Text(o, "createdAt"),
            };
            bool favorite;
            if (bool.TryParse(Text(o, "favorite") ?? "", out favorite))
                request.Favorite = favorite;
            double rating;
            if (double.TryParse(Text(o, "rating") ?? "", NumberStyles.Float, CultureInfo.InvariantCulture, out rating))
                request.Rating = (int)rating;
            if (o.TryGetValue("dependencies", out deps) && deps is List<object>)
                request.Dependencies = ((List<object>)deps).Where(d => d != null).Select(d => d.ToString()).ToList();
            return request;
        }

        private static string IdOf(object action)
        {
            var o = action as Dictionary<string, object>;
            return o == null ? "" : Text(o, "id") ?? "";
        }

        private static string Text(Dictionary<string, object> o, string name)
        {
            object value;
            if (!o.TryGetValue(name, out value) || value == null)
                return null;
            if (value is bool)
                return (bool)value ? "true" : "false";
            if (value is double)
                return ((double)value).ToString("R", CultureInfo.InvariantCulture);
            return value.ToString();
        }

        private static bool Same(string a, string b)
        {
            return string.Equals((a ?? "").Trim(), (b ?? "").Trim(), StringComparison.OrdinalIgnoreCase);
        }
    }
}
