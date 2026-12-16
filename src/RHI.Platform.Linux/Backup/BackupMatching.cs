namespace RHI.Platform.Linux.Backup;

/// <summary>
/// #322 (upstream 2.9.5 <c>BackupMatching</c>): this PC's game for each game in a backup. First the store's own id (a Steam
/// AppID or Heroic app name is the same on every PC, wherever the game is installed); then the same name in the same store;
/// then the same name in another store when there is only one such game on both sides (bought again elsewhere). Never by
/// folder: drives, mount points and user names change after a reinstall. Each of this PC's games is matched at most once.
/// </summary>
public static class BackupMatching
{
    /// <summary>For each backed-up game, the index of its match in <paramref name="current"/>, or -1.</summary>
    public static int[] Match(IReadOnlyList<BackupGame> backup, IReadOnlyList<(string Key, string Name, string Store)> current)
    {
        var result = new int[backup.Count];
        Array.Fill(result, -1);
        var used = new bool[current.Count];

        void Pass(Func<BackupGame, (string Key, string Name, string Store), bool> same)
        {
            for (var i = 0; i < backup.Count; i++)
            {
                if (result[i] >= 0) continue;
                for (var j = 0; j < current.Count; j++)
                {
                    if (used[j] || !same(backup[i], current[j])) continue;
                    result[i] = j;
                    used[j] = true;
                    break;
                }
            }
        }

        static bool StoreKey(string key) => key.StartsWith("steam:", StringComparison.Ordinal) || key.StartsWith("heroic:", StringComparison.Ordinal);
        Pass((b, c) => StoreKey(b.Key) && string.Equals(b.Key, c.Key, StringComparison.OrdinalIgnoreCase));
        Pass((b, c) => string.Equals(b.Name, c.Name, StringComparison.OrdinalIgnoreCase) && string.Equals(b.Store, c.Store, StringComparison.OrdinalIgnoreCase));

        // The same name in another store, only when it is the only one with that name on both sides.
        for (var i = 0; i < backup.Count; i++)
        {
            if (result[i] >= 0) continue;
            var name = backup[i].Name;
            if (backup.Count(b => string.Equals(b.Name, name, StringComparison.OrdinalIgnoreCase)) != 1) continue;
            var matches = Enumerable.Range(0, current.Count).Where(j => string.Equals(current[j].Name, name, StringComparison.OrdinalIgnoreCase)).ToList();
            if (matches.Count == 1 && !used[matches[0]])
            {
                result[i] = matches[0];
                used[matches[0]] = true;
            }
        }
        return result;
    }
}
