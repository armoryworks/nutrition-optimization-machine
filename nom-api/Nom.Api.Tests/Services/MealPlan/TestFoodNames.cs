using System.Globalization;
using System.Threading;

namespace Nom.Api.Tests.Services.MealPlan
{
    /// <summary>Names for the foods the diet tests make, unique in a run and built of digits after the head, so no restriction pattern reads a word in a name (a hex name once spelt "beef" and Vegetarian held the meal by it).</summary>
    internal static class TestFoodNames
    {
        private static long count;

        internal static string Next(string head) => head + " " + Interlocked.Increment(ref count).ToString(CultureInfo.InvariantCulture);
    }
}
