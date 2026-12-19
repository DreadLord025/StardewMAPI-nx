namespace StardewMAPI.Nx.GamePatcher.Patching;

/// <summary>Computes the insert/delete/substitute distance between two instruction text sequences.</summary>
internal static class InstructionDiff
{
    /// <summary>
    /// Returns the Levenshtein distance between <paramref name="before"/> and <paramref name="after"/>, where replacing one
    /// instruction counts as one change. Both sequences are small (edited methods only).
    /// </summary>
    public static int Distance(IReadOnlyList<string> before, IReadOnlyList<string> after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        int rows = before.Count;
        int columns = after.Count;
        if (rows == 0)
        {
            return columns;
        }

        if (columns == 0)
        {
            return rows;
        }

        var previous = new int[columns + 1];
        var current = new int[columns + 1];
        for (int j = 0; j <= columns; j++)
        {
            previous[j] = j;
        }

        for (int i = 1; i <= rows; i++)
        {
            current[0] = i;
            for (int j = 1; j <= columns; j++)
            {
                int substitutionCost = string.Equals(before[i - 1], after[j - 1], StringComparison.Ordinal) ? 0 : 1;
                int deletion = current[j - 1] + 1;
                int insertion = previous[j] + 1;
                int substitution = previous[j - 1] + substitutionCost;
                current[j] = Math.Min(Math.Min(deletion, insertion), substitution);
            }

            (previous, current) = (current, previous);
        }

        return previous[columns];
    }
}
