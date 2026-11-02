using System;
using System.Globalization;

namespace VarManager.Core.Shared
{
    /// <summary>
    /// A package's identity from its file name, Creator.PackageName.Version.var. Creator and
    /// package compare case-insensitively (VaM treats them that way); the original spelling is kept
    /// for display and for file names.
    /// </summary>
    /// <remarks>Plugin-compatible: pure string logic, no System.IO, C# 7.3.</remarks>
    public sealed class PackageName : IEquatable<PackageName>, IComparable<PackageName>
    {
        public const string Extension = ".var";

        /// <summary>Compares creators, package ids and full names the way VaM does.</summary>
        public static readonly StringComparer Comparer = StringComparer.OrdinalIgnoreCase;

        public PackageName(string creator, string package, int version)
        {
            string error;
            if (!IsValidPart(creator, "creator", out error) || !IsValidPart(package, "package name", out error))
                throw new ArgumentException(error);
            if (version < 0)
                throw new ArgumentOutOfRangeException("version", "The version can't be negative.");

            Creator = creator;
            Package = package;
            Version = version;
        }

        public string Creator { get; private set; }

        public string Package { get; private set; }

        public int Version { get; private set; }

        /// <summary>Creator.Package: the same for every version of the package.</summary>
        public string PackageId
        {
            get { return Creator + "." + Package; }
        }

        /// <summary>Creator.Package.Version: how other packages reference this exact version.</summary>
        public string FullName
        {
            get { return PackageId + "." + Version.ToString(CultureInfo.InvariantCulture); }
        }

        public string FileName
        {
            get { return FullName + Extension; }
        }

        /// <summary>
        /// Parses a file name (or a path: everything before the last / or \ is ignored). Never throws:
        /// returns false and a reason a person can read.
        /// </summary>
        public static bool TryParseFileName(string fileName, out PackageName name, out string error)
        {
            name = null;
            if (string.IsNullOrEmpty(fileName))
            {
                error = "The file name is empty.";
                return false;
            }

            var lastSeparator = Math.Max(fileName.LastIndexOf('/'), fileName.LastIndexOf('\\'));
            var bare = lastSeparator >= 0 ? fileName.Substring(lastSeparator + 1) : fileName;

            if (!bare.EndsWith(Extension, StringComparison.OrdinalIgnoreCase))
            {
                error = "It isn't a .var file.";
                return false;
            }

            return TryParseFullName(bare.Substring(0, bare.Length - Extension.Length), out name, out error);
        }

        /// <summary>Parses Creator.Package.Version (no extension). Never throws.</summary>
        public static bool TryParseFullName(string fullName, out PackageName name, out string error)
        {
            name = null;
            if (string.IsNullOrEmpty(fullName))
            {
                error = "The name is empty.";
                return false;
            }

            var parts = fullName.Split('.');
            if (parts.Length != 3)
            {
                error = parts.Length < 3
                    ? "The name needs three parts: Creator.Package.Version."
                    : "The name has too many dots; it should be Creator.Package.Version.";
                return false;
            }

            if (!IsValidPart(parts[0], "creator", out error) || !IsValidPart(parts[1], "package name", out error))
                return false;

            int version;
            if (!TryParseVersion(parts[2], out version))
            {
                error = "The version \"" + parts[2] + "\" isn't a whole number.";
                return false;
            }

            name = new PackageName(parts[0], parts[1], version);
            error = null;
            return true;
        }

        /// <summary>Digits only, no sign or spaces, fits in an int.</summary>
        public static bool TryParseVersion(string text, out int version)
        {
            version = 0;
            if (string.IsNullOrEmpty(text))
                return false;
            for (var i = 0; i < text.Length; i++)
            {
                if (text[i] < '0' || text[i] > '9')
                    return false;
            }
            return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out version);
        }

        /// <summary>True when both names belong to the same package, whatever the version or case.</summary>
        public bool IsSamePackage(PackageName other)
        {
            return other != null && Comparer.Equals(Creator, other.Creator) && Comparer.Equals(Package, other.Package);
        }

        public bool Equals(PackageName other)
        {
            return IsSamePackage(other) && Version == other.Version;
        }

        public override bool Equals(object obj)
        {
            return Equals(obj as PackageName);
        }

        public override int GetHashCode()
        {
            unchecked
            {
                var hash = Comparer.GetHashCode(Creator);
                hash = hash * 31 + Comparer.GetHashCode(Package);
                return hash * 31 + Version;
            }
        }

        /// <summary>Orders by creator, then package (case-insensitive), then version.</summary>
        public int CompareTo(PackageName other)
        {
            if (other == null)
                return 1;
            var c = Comparer.Compare(Creator, other.Creator);
            if (c != 0)
                return c;
            c = Comparer.Compare(Package, other.Package);
            return c != 0 ? c : Version.CompareTo(other.Version);
        }

        public override string ToString()
        {
            return FullName;
        }

        public static bool operator ==(PackageName a, PackageName b)
        {
            return ReferenceEquals(a, b) || (!ReferenceEquals(a, null) && a.Equals(b));
        }

        public static bool operator !=(PackageName a, PackageName b)
        {
            return !(a == b);
        }

        private static bool IsValidPart(string part, string what, out string error)
        {
            if (string.IsNullOrEmpty(part))
            {
                error = "The " + what + " is empty.";
                return false;
            }
            if (part.Trim().Length != part.Length)
            {
                error = "The " + what + " starts or ends with a space.";
                return false;
            }
            for (var i = 0; i < part.Length; i++)
            {
                var c = part[i];
                if (c == '.' || c == '/' || c == '\\' || c == ':' || c < ' ')
                {
                    error = "The " + what + " contains a character VaM doesn't allow in names.";
                    return false;
                }
            }
            error = null;
            return true;
        }
    }
}
