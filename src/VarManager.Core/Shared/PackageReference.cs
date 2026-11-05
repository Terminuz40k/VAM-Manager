using System;
using System.Collections.Generic;
using System.Globalization;

namespace VarManager.Core.Shared
{
    /// <summary>The kinds of <see cref="PackageReference"/>. Int constants, not an enum: VaM's plugin compiler crashes on enums.</summary>
    public static class ReferenceKind
    {
        /// <summary>Creator.Package.12: exactly version 12.</summary>
        public const int Exact = 0;

        /// <summary>Creator.Package.latest: the newest installed version.</summary>
        public const int Latest = 1;

        /// <summary>Creator.Package.min12: version 12 or newer; the newest one wins.</summary>
        public const int Minimum = 2;
    }

    /// <summary>
    /// A dependency reference as written in meta.json or in scene and preset JSON:
    /// Creator.Package.12, Creator.Package.latest or Creator.Package.min12.
    /// </summary>
    /// <remarks>Plugin-compatible: pure string logic, no System.IO, C# 7.3.</remarks>
    public sealed class PackageReference : IEquatable<PackageReference>
    {
        private const string LatestText = "latest";
        private const string MinPrefix = "min";

        public PackageReference(string creator, string package, int kind, int version)
        {
            Creator = creator;
            Package = package;
            Kind = kind;
            Version = kind == ReferenceKind.Latest ? 0 : version;
        }

        public string Creator { get; private set; }

        public string Package { get; private set; }

        /// <summary>One of the <see cref="ReferenceKind"/> constants.</summary>
        public int Kind { get; private set; }

        /// <summary>The exact or minimum version. 0 for .latest.</summary>
        public int Version { get; private set; }

        public string PackageId
        {
            get { return Creator + "." + Package; }
        }

        /// <summary>The canonical text: Creator.Package.12, .latest or .min12.</summary>
        public override string ToString()
        {
            switch (Kind)
            {
                case ReferenceKind.Latest:
                    return PackageId + "." + LatestText;
                case ReferenceKind.Minimum:
                    return PackageId + "." + MinPrefix + Version.ToString(CultureInfo.InvariantCulture);
                default:
                    return PackageId + "." + Version.ToString(CultureInfo.InvariantCulture);
            }
        }

        /// <summary>
        /// Parses a reference. "latest" and "min" are matched case-insensitively. Never throws:
        /// returns false and a reason a person can read.
        /// </summary>
        public static bool TryParse(string text, out PackageReference reference, out string error)
        {
            reference = null;
            if (string.IsNullOrEmpty(text))
            {
                error = "The reference is empty.";
                return false;
            }

            var trimmed = text.Trim();
            var lastDot = trimmed.LastIndexOf('.');
            if (lastDot <= 0 || lastDot == trimmed.Length - 1)
            {
                error = "\"" + text + "\" isn't a package reference (Creator.Package.Version).";
                return false;
            }

            var head = trimmed.Substring(0, lastDot);
            var versionText = trimmed.Substring(lastDot + 1);

            int kind;
            int version;
            if (string.Equals(versionText, LatestText, StringComparison.OrdinalIgnoreCase))
            {
                kind = ReferenceKind.Latest;
                version = 0;
            }
            else if (versionText.StartsWith(MinPrefix, StringComparison.OrdinalIgnoreCase)
                     && PackageName.TryParseVersion(versionText.Substring(MinPrefix.Length), out version))
            {
                kind = ReferenceKind.Minimum;
            }
            else if (PackageName.TryParseVersion(versionText, out version))
            {
                kind = ReferenceKind.Exact;
            }
            else
            {
                error = "\"" + versionText + "\" isn't a version: use a number, latest or minN.";
                return false;
            }

            // Reuse the package-name rules for the creator and package parts.
            PackageName name;
            string nameError;
            if (!PackageName.TryParseFullName(head + ".0", out name, out nameError))
            {
                error = "\"" + text + "\": " + nameError;
                return false;
            }

            reference = new PackageReference(name.Creator, name.Package, kind, version);
            error = null;
            return true;
        }

        /// <summary>True when <paramref name="name"/> is a version of the referenced package that satisfies it.</summary>
        public bool IsSatisfiedBy(PackageName name)
        {
            if (name == null || !IsSamePackage(name.Creator, name.Package))
                return false;
            switch (Kind)
            {
                case ReferenceKind.Exact:
                    return name.Version == Version;
                case ReferenceKind.Minimum:
                    return name.Version >= Version;
                default:
                    return true;
            }
        }

        /// <summary>
        /// Picks the version this reference resolves to among <paramref name="availableVersions"/>:
        /// the exact one, or the newest (for .latest and .minN). False when nothing satisfies it.
        /// </summary>
        public bool TryResolve(IEnumerable<int> availableVersions, out int version)
        {
            version = -1;
            if (availableVersions == null)
                return false;

            foreach (var v in availableVersions)
            {
                switch (Kind)
                {
                    case ReferenceKind.Exact:
                        if (v == Version)
                        {
                            version = v;
                            return true;
                        }
                        break;
                    case ReferenceKind.Minimum:
                        if (v >= Version && v > version)
                            version = v;
                        break;
                    default:
                        if (v > version)
                            version = v;
                        break;
                }
            }
            return version >= 0 && Kind != ReferenceKind.Exact;
        }

        /// <summary>
        /// Picks the package this reference resolves to among <paramref name="candidates"/>, which may
        /// include other packages. False when no version of the referenced package satisfies it.
        /// </summary>
        public bool TryResolve(IEnumerable<PackageName> candidates, out PackageName resolved)
        {
            resolved = null;
            if (candidates == null)
                return false;

            var versions = new List<int>();
            var byVersion = new Dictionary<int, PackageName>();
            foreach (var candidate in candidates)
            {
                if (candidate == null || !IsSamePackage(candidate.Creator, candidate.Package))
                    continue;
                versions.Add(candidate.Version);
                byVersion[candidate.Version] = candidate;
            }

            int version;
            if (!TryResolve(versions, out version))
                return false;
            resolved = byVersion[version];
            return true;
        }

        public bool Equals(PackageReference other)
        {
            return other != null
                && IsSamePackage(other.Creator, other.Package)
                && Kind == other.Kind
                && Version == other.Version;
        }

        public override bool Equals(object obj)
        {
            return Equals(obj as PackageReference);
        }

        public override int GetHashCode()
        {
            unchecked
            {
                var hash = PackageName.Comparer.GetHashCode(Creator);
                hash = hash * 31 + PackageName.Comparer.GetHashCode(Package);
                hash = hash * 31 + (int)Kind;
                return hash * 31 + Version;
            }
        }

        private bool IsSamePackage(string creator, string package)
        {
            return PackageName.Comparer.Equals(Creator, creator) && PackageName.Comparer.Equals(Package, package);
        }
    }
}
