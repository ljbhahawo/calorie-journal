using System.Text.Json.Serialization;

namespace CalorieJournal.Core;

public sealed record FatCarbs(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? FatHundredths,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? CarbohydrateHundredths)
{
    public static FatCarbs? FromValues(long? fat, long? carbohydrate) =>
        fat is null && carbohydrate is null ? null : new(fat, carbohydrate);

    public static void Validate(FatCarbs? value, bool per100g)
    {
        if (value is null) return;
        var maximum = per100g ? 10000 : 10000000;
        var label = per100g ? "每100克" : "本项";
        Validation.Require(value.FatHundredths is null || value.FatHundredths >= 0 && value.FatHundredths <= maximum, label + "脂肪克数超出范围。");
        Validation.Require(value.CarbohydrateHundredths is null || value.CarbohydrateHundredths >= 0 && value.CarbohydrateHundredths <= maximum, label + "碳水克数超出范围。");
        Validation.Require(value.FatHundredths is not null || value.CarbohydrateHundredths is not null, "空营养字段应省略。");
    }

    public static FatCarbs? ForWeight(long gramsTenths, FatCarbs? per100g)
    {
        Validate(per100g, true);
        Validation.Require(gramsTenths is >= 1 and <= 1000000, "脂肪和碳水计算需要有效可食重量。");
        long? Scale(long? value) => value is { } amount ? Nutrition.Round(gramsTenths * (decimal)amount / 1000m) : null;
        return FromValues(Scale(per100g?.FatHundredths), Scale(per100g?.CarbohydrateHundredths));
    }

    public static string Describe(FatCarbs? value) =>
        $"脂肪 {Nutrition.GramsText(value?.FatHundredths)} · 碳水 {Nutrition.GramsText(value?.CarbohydrateHundredths)}";

    public static string Summarize(IEnumerable<IntakeEntry> entries)
    {
        var values = entries.Select(entry => entry.Macros).ToArray();
        return $"脂肪 {Total(values.Select(x => x?.FatHundredths))} · 碳水 {Total(values.Select(x => x?.CarbohydrateHundredths))}";
    }

    private static string Total(IEnumerable<long?> amounts)
    {
        var values = amounts.ToArray();
        var missing = values.Count(x => x is null);
        if (missing == values.Length) return "未填写";
        return Nutrition.GramsText(values.Sum()) + (missing > 0 ? $"（{missing}项未填写）" : "");
    }
}
