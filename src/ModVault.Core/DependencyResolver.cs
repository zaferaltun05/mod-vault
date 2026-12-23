using System.Text.RegularExpressions;

namespace ModVault.Core;

public readonly record struct SemVer(int Major, int Minor, int Patch) : IComparable<SemVer>
{
    public int CompareTo(SemVer other)
    {
        var c = Major.CompareTo(other.Major);
        if (c != 0) return c;
        c = Minor.CompareTo(other.Minor);
        return c != 0 ? c : Patch.CompareTo(other.Patch);
    }

    public static bool TryParse(string? raw, out SemVer ver)
    {
        ver = default;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var s = raw.Trim().TrimStart('v', 'V');
        var dash = s.IndexOf('-');
        if (dash >= 0) s = s[..dash];
        var parts = s.Split('.');
        if (parts.Length is < 1 or > 3) return false;
        if (!int.TryParse(parts[0], out var maj) || maj < 0) return false;
        int min = 0, pat = 0;
        if (parts.Length >= 2 && (!int.TryParse(parts[1], out min) || min < 0)) return false;
        if (parts.Length == 3 && (!int.TryParse(parts[2], out pat) || pat < 0)) return false;
        ver = new SemVer(maj, min, pat);
        return true;
    }

    public override string ToString() => $"{Major}.{Minor}.{Patch}";
}

public static partial class DependencyResolver
{
    public sealed record DependencySpec(string TargetName, string? VersionRange);

    /// <summary>
    /// Evaluates SemVer constraint expressions such as ">=1.2.0", "&lt;2.0.0", "^1.2.0", "~1.2.0", "1.2.0", or ">=1.0.0,&lt;2.0.0".
    /// </summary>
    public static bool SatisfiesRange(string versionText, string? rangeText)
    {
        if (string.IsNullOrWhiteSpace(rangeText) || rangeText.Trim() == "*") return true;
        if (!SemVer.TryParse(versionText, out var actual)) return false;

        var clauses = rangeText.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var clause in clauses)
        {
            if (clause.StartsWith(">="))
            {
                if (!SemVer.TryParse(clause[2..], out var bound) || actual.CompareTo(bound) < 0) return false;
            }
            else if (clause.StartsWith("<="))
            {
                if (!SemVer.TryParse(clause[2..], out var bound) || actual.CompareTo(bound) > 0) return false;
            }
            else if (clause.StartsWith('>'))
            {
                if (!SemVer.TryParse(clause[1..], out var bound) || actual.CompareTo(bound) <= 0) return false;
            }
            else if (clause.StartsWith('<'))
            {
                if (!SemVer.TryParse(clause[1..], out var bound) || actual.CompareTo(bound) >= 0) return false;
            }
            else if (clause.StartsWith('^'))
            {
                if (!SemVer.TryParse(clause[1..], out var bound)) return false;
                var upper = bound.Major > 0
                    ? new SemVer(bound.Major + 1, 0, 0)
                    : bound.Minor > 0
                        ? new SemVer(0, bound.Minor + 1, 0)
                        : new SemVer(0, 0, bound.Patch + 1);
                if (actual.CompareTo(bound) < 0 || actual.CompareTo(upper) >= 0) return false;
            }
            else if (clause.StartsWith('~'))
            {
                if (!SemVer.TryParse(clause[1..], out var bound)) return false;
                var upper = new SemVer(bound.Major, bound.Minor + 1, 0);
                if (actual.CompareTo(bound) < 0 || actual.CompareTo(upper) >= 0) return false;
            }
            else
            {
                var eq = clause.StartsWith('=') ? clause[1..] : clause;
                if (!SemVer.TryParse(eq, out var bound) || actual.CompareTo(bound) != 0) return false;
            }
        }
        return true;
    }

    /// <param name="names">Existing mod names. "SkyUI 5" is a name if there is such a mod, otherwise SkyUI in version 5.</param>
    public static IReadOnlyList<DependencySpec> ParseSpecs(string? raw, IReadOnlySet<string>? names = null)
    {
        var list = new List<DependencySpec>();
        if (string.IsNullOrWhiteSpace(raw) || raw.Length > MaxRuleLength) return list;
        foreach (var item in Regex.Split(raw, @";|,(?!\s*[<>=^~])"))
        {
            var trimmed = item.Trim();
            if (string.IsNullOrEmpty(trimmed)) continue;
            if (names?.Contains(trimmed) == true)
            {
                list.Add(new DependencySpec(trimmed, null));
                continue;
            }
            var m = SpecRegex().Match(trimmed);
            if (m.Success)
            {
                var name = m.Groups[1].Value.Trim();
                var range = (m.Groups[2].Success ? m.Groups[2] : m.Groups[3]).Value.Trim();
                if (!string.IsNullOrEmpty(name))
                    list.Add(new DependencySpec(name, string.IsNullOrEmpty(range) ? null : range));
            }
        }
        return list;
    }

    /// <summary>
    /// Computes topological load order (Kahn's algorithm), detects dependency cycles with exact cycle path,
    /// missing dependencies, unsatisfied SemVer ranges, and active incompatibilities.
    /// </summary>
    public static TopologicalSortResult Resolve(IReadOnlyList<ModEntry> mods)
    {
        var activeMods = mods.Where(m => m.Enabled).ToList();
        var warnings = new List<DependencyWarning>();
        var byName = new Dictionary<string, ModEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in activeMods)
            byName[m.Name] = m;

        var names = mods.Select(m => m.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Adjacency list: prerequisiteId -> dependentIds (prerequisite must load BEFORE dependent)
        var adj = activeMods.ToDictionary(m => m.Id, _ => new List<string>(), StringComparer.Ordinal);
        var inDegree = activeMods.ToDictionary(m => m.Id, _ => 0, StringComparer.Ordinal);
        var byId = activeMods.ToDictionary(m => m.Id, StringComparer.Ordinal);

        foreach (var mod in activeMods)
        {
            // 1. Required dependencies (with optional SemVer range)
            foreach (var spec in ParseSpecs(mod.RequiresMod, names))
            {
                if (!byName.TryGetValue(spec.TargetName, out var dep))
                {
                    warnings.Add(new DependencyWarning(
                        mod.Name, "Error", "MissingDependency",
                        $"Missing required dependency: '{spec.TargetName}'" + (spec.VersionRange is not null ? $" ({spec.VersionRange})" : "") + ".",
                        Target: spec.TargetName, Range: spec.VersionRange ?? ""));
                    continue;
                }
                if (dep.Id == mod.Id)
                {
                    warnings.Add(new DependencyWarning(mod.Name, "Error", "DependencyCycle", $"Self-dependency detected on '{mod.Name}'.", Target: mod.Name));
                    adj[dep.Id].Add(mod.Id);
                    inDegree[mod.Id]++;
                    continue;
                }
                if (!SatisfiesRange(dep.Version, spec.VersionRange))
                {
                    warnings.Add(new DependencyWarning(
                        mod.Name, "Error", "VersionMismatch",
                        $"Requires '{dep.Name}' {spec.VersionRange}, but active version is {dep.Version}.",
                        Target: dep.Name, Range: spec.VersionRange ?? "", Found: dep.Version));
                }
                if (!adj[dep.Id].Contains(mod.Id))
                {
                    adj[dep.Id].Add(mod.Id);
                    inDegree[mod.Id]++;
                }
            }

            // 2. Soft load_after ordering constraints
            foreach (var afterName in (mod.LoadAfter ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (byName.TryGetValue(afterName, out var dep) && !adj[dep.Id].Contains(mod.Id))
                {
                    adj[dep.Id].Add(mod.Id);
                    inDegree[mod.Id]++;
                }
            }

            // 3. Declared incompatibilities
            foreach (var confName in (mod.ConflictsWith ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (byName.ContainsKey(confName))
                {
                    warnings.Add(new DependencyWarning(
                        mod.Name, "Warning", "IncompatibleMod",
                        $"Declared incompatible with active mod '{confName}'.", Target: confName));
                }
            }
        }

        // Kahn's topological sort with deterministic tie-breaking by existing LoadOrder then Name
        var ready = new SortedSet<ModEntry>(Comparer<ModEntry>.Create((a, b) =>
        {
            var c = a.LoadOrder.CompareTo(b.LoadOrder);
            return c != 0 ? c : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        }));

        foreach (var m in activeMods)
        {
            if (inDegree[m.Id] == 0) ready.Add(m);
        }

        var ordered = new List<string>();
        while (ready.Count > 0)
        {
            var cur = ready.Min!;
            ready.Remove(cur);
            ordered.Add(cur.Id);

            foreach (var nextId in adj[cur.Id])
            {
                inDegree[nextId]--;
                if (inDegree[nextId] == 0)
                    ready.Add(byId[nextId]);
            }
        }

        if (ordered.Count < activeMods.Count)
        {
            var cycleNames = FindCycleNames(activeMods, adj, byId);
            warnings.Add(new DependencyWarning(
                cycleNames.FirstOrDefault() ?? "Cycle",
                "Error",
                "DependencyCycle",
                $"Dependency cycle detected: {string.Join(" -> ", cycleNames)}.", Target: string.Join(" → ", cycleNames)));
            return new TopologicalSortResult(false, true, cycleNames, ordered, warnings);
        }

        return new TopologicalSortResult(true, false, [], ordered, warnings);
    }

    private static IReadOnlyList<string> FindCycleNames(
        IReadOnlyList<ModEntry> mods,
        Dictionary<string, List<string>> adj,
        Dictionary<string, ModEntry> byId)
    {
        var state = new Dictionary<string, int>(StringComparer.Ordinal); // 0=unvisited, 1=visiting, 2=done
        var stack = new List<string>();

        List<string>? Dfs(string u)
        {
            state[u] = 1;
            stack.Add(u);
            foreach (var v in adj[u])
            {
                var st = state.GetValueOrDefault(v, 0);
                if (st == 1)
                {
                    var idx = stack.IndexOf(v);
                    var cycle = stack.Skip(idx).Select(id => byId[id].Name).ToList();
                    cycle.Add(byId[v].Name);
                    return cycle;
                }
                if (st == 0)
                {
                    var found = Dfs(v);
                    if (found is not null) return found;
                }
            }
            stack.RemoveAt(stack.Count - 1);
            state[u] = 2;
            return null;
        }

        foreach (var m in mods)
        {
            if (state.GetValueOrDefault(m.Id, 0) == 0)
            {
                var found = Dfs(m.Id);
                if (found is not null) return found;
            }
        }
        return ["Cycle"];
    }

    /// <summary>Rules come from shared profiles too, so their length and the time to read them are limited.</summary>
    public const int MaxRuleLength = 2000;

    public static string CheckedRule(string? rule)
    {
        var text = rule?.Trim() ?? "";
        return text.Length <= MaxRuleLength ? text : throw VaultError.Argument("ruleTooLong", $"A rule cannot be longer than {MaxRuleLength} characters.");
    }

    // A version without an operator needs a space or @ before it, so that DX11 stays a name.
    [GeneratedRegex(@"^([^@<>^~=]+?)(?:\s*(?:@\s*)?([<>^~=].*)|(?:\s*@\s*|\s+)(\d+(?:\.\d+){0,2}))?$", RegexOptions.NonBacktracking)]
    private static partial Regex SpecRegex();
}
