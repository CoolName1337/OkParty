using System.Security.Cryptography;

namespace OkParty.Games.Alias;

/// <summary>Small, deterministic game-rule operations shared by Alias turn transitions.</summary>
internal static class AliasTurnRules
{
    public static int CalculateScore(int turnStartingScore, IEnumerable<int> scoreDeltas) =>
        Math.Max(0, turnStartingScore + scoreDeltas.Sum());

    public static bool HasReachedTargetScore(int score, int targetScore) => score >= targetScore;

    public static T[] ShuffleDeck<T>(IReadOnlyList<T> cards)
    {
        var shuffled = cards.ToArray();
        for (var index = shuffled.Length - 1; index > 0; index--)
        {
            var swapIndex = RandomNumberGenerator.GetInt32(index + 1);
            (shuffled[index], shuffled[swapIndex]) = (shuffled[swapIndex], shuffled[index]);
        }
        return shuffled;
    }
}
