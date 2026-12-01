using System.Globalization;
using CalorieJournal.Core;

namespace CalorieJournal.Desktop;

internal static class FatCarbInput
{
    public static string Format(long? value) => (value / 100m)?.ToString("0.00", CultureInfo.InvariantCulture) ?? "";

    public static FatCarbs? Read(string fat, string carbohydrate, bool per100g)
    {
        var prefix = per100g ? "每100克" : "本项";
        long? ReadAmount(string text, string nutrient) => string.IsNullOrWhiteSpace(text) ? null
            : Validation.Scaled(Validation.Number(text, prefix + nutrient), 100, 0, per100g ? 100m : 100000m, prefix + nutrient);
        return FatCarbs.FromValues(ReadAmount(fat, "脂肪"), ReadAmount(carbohydrate, "碳水"));
    }

    public static string Preview(bool weightMode, string fat, string carbohydrate, Func<long> readWeight)
    {
        try
        {
            var amounts = Read(fat, carbohydrate, weightMode);
            if (weightMode && amounts is not null) amounts = FatCarbs.ForWeight(readWeight(), amounts);
            return FatCarbs.Describe(amounts);
        }
        catch (ValidationException ex) { return ex.Message; }
    }
}
