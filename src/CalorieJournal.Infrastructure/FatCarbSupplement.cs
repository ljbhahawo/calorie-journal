using System.Security.Cryptography;
using CalorieJournal.Core;

namespace CalorieJournal.Infrastructure;

public sealed record FatCarbSource(string Provider, string NutritionVersion, string ArchiveSha256, string CatalogSha256, Dictionary<string, FatCarbs?> Foods);

public sealed record FatCarbSupplement(int FormatVersion, string Version, FatCarbSource[] Catalogs)
{
    public const string SupplementVersion = "fat-carbs-2026-12-01.1";
    private const string Sha256 = "B8950527920B229B98D996CA68DC995437754CEA60402C9AE9229B0DB1DE22ED";

    public static FoodReferenceCatalog Apply(FoodReferenceCatalog catalog, string directory, bool bundled)
    {
        var supplementPath = Path.Combine(directory, "fat-carbs.json");
        using (var stream = File.OpenRead(supplementPath))
            Validation.Require(Convert.ToHexString(SHA256.HashData(stream)) == Sha256, "脂肪和碳水补充文件校验不一致，请使用完整程序包。");
        var supplement = JsonFiles.Read<FatCarbSupplement>(supplementPath);
        Validation.Require(supplement.FormatVersion == 1 && supplement.Version == SupplementVersion, "脂肪和碳水补充版本无效。");
        var source = supplement.Catalogs.Single(x => x.Provider == catalog.Provider);
        if (bundled)
        {
            using var stream = File.OpenRead(Path.Combine(directory, catalog.Provider == "TFDA" ? "tfda.json" : "usda.json"));
            Validation.Require(source.NutritionVersion == catalog.Version && source.CatalogSha256 == Convert.ToHexString(SHA256.HashData(stream)), "脂肪、碳水与原热量目录不一致。");
        }
        if (!source.ArchiveSha256.Equals(catalog.ArchiveSha256, StringComparison.OrdinalIgnoreCase))
        {
            Validation.Require(!bundled, "脂肪、碳水与内置官方原档不一致。");
            return catalog;
        }
        Validation.Require(source.Foods.Count == catalog.Foods.Length, "脂肪和碳水目录数量不一致。");
        var fields = catalog.Provider == "TFDA" ? "粗脂肪/總碳水化合物" : "USDA 1004/1005";
        return catalog with { Foods = catalog.Foods.Select(food =>
        {
            Validation.Require(source.Foods.TryGetValue(food.SourceId, out var macros), "脂肪和碳水目录缺少来源编号。");
            FatCarbs.Validate(macros, true);
            return food with { MacrosPer100g = macros, SourceNote = food.SourceNote + $"；脂肪和碳水按{fields}，g/100g" };
        }).ToArray() };
    }

    public static FoodPackage EnrichBuiltin(FoodPackage package, string directory)
    {
        var catalog = Apply(JsonFiles.Read<FoodReferenceCatalog>(Path.Combine(directory, "usda.json")), directory, true);
        var byId = catalog.Foods.ToDictionary(x => x.SourceId);
        return package with { Foods = package.Foods.Select(food =>
        {
            Validation.Require(food.SourceKind == catalog.Provider && food.SourceVersion == catalog.Version && byId.TryGetValue(food.SourceId, out _), "内置食物与脂肪、碳水来源不匹配。");
            return food with { MacrosPer100g = byId[food.SourceId].MacrosPer100g };
        }).ToArray() };
    }
}
