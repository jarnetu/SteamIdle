using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace SteamIdle
{
    internal static class SteamSchema
    {
        internal static Dictionary<string, bool> AchievementNames(string steamRoot, uint appId)
        {
            string id = appId.ToString(CultureInfo.InvariantCulture);
            string path = Path.Combine(steamRoot, "appcache", "stats", "UserGameStatsSchema_" + id + ".bin");
            var names = new Dictionary<string, bool>(StringComparer.Ordinal);
            if (!File.Exists(path))
                return names;

            try
            {
                using (var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new BinaryReader(stream))
                {
                    if (stream.Length > 32 * 1024 * 1024)
                        return names;
                    var schema = ReadNodes(reader, 0).FirstOrDefault(node => node.IsNamed(id));
                    var stats = schema == null ? null : schema.Child("stats");
                    if (stats == null)
                        return names;

                    foreach (var stat in stats.Children)
                    foreach (var bits in stat.Children.Where(node => node.IsNamed("bits")))
                    foreach (var bit in bits.Children)
                    {
                        Node name = bit.Child("name");
                        if (name == null || String.IsNullOrWhiteSpace(name.Text))
                            continue;
                        Node permission = bit.Child("permission");
                        int mask;
                        bool locked = permission != null && Int32.TryParse(permission.Text, out mask) && (mask & 3) != 0;
                        bool previouslyLocked;
                        names.TryGetValue(name.Text, out previouslyLocked);
                        names[name.Text] = locked || previouslyLocked;
                    }
                }
            }
            catch (InvalidDataException) { names.Clear(); }
            catch (IOException) { names.Clear(); }
            catch (UnauthorizedAccessException) { names.Clear(); }
            return names;
        }

        // This cache contains Valve binary KeyValues with inline UTF-8 keys.
        private static List<Node> ReadNodes(BinaryReader reader, int depth)
        {
            if (depth > 32)
                throw new InvalidDataException("Steam stats schema is nested too deeply.");

            var nodes = new List<Node>();
            byte type;
            while ((type = reader.ReadByte()) != 8)
            {
                var node = new Node(ReadText(reader));
                switch (type)
                {
                    case 0:
                        node.Children = ReadNodes(reader, depth + 1);
                        break;
                    case 1:
                        node.Text = ReadText(reader);
                        break;
                    case 2:
                        node.Text = reader.ReadInt32().ToString(CultureInfo.InvariantCulture);
                        break;
                    case 3:
                    case 4:
                    case 6:
                        reader.ReadUInt32();
                        break;
                    case 7:
                        reader.ReadUInt64();
                        break;
                    default:
                        throw new InvalidDataException("Unsupported field in Steam stats schema.");
                }
                nodes.Add(node);
            }
            return nodes;
        }

        private static string ReadText(BinaryReader reader)
        {
            var bytes = new List<byte>();
            byte value;
            while ((value = reader.ReadByte()) != 0)
                bytes.Add(value);
            return Encoding.UTF8.GetString(bytes.ToArray());
        }

        private sealed class Node
        {
            internal readonly string Key;
            internal string Text;
            internal IEnumerable<Node> Children = Enumerable.Empty<Node>();

            internal Node(string key) { Key = key; }
            internal bool IsNamed(string key) { return String.Equals(Key, key, StringComparison.OrdinalIgnoreCase); }
            internal Node Child(string key) { return Children.FirstOrDefault(child => child.IsNamed(key)); }
        }
    }
}
