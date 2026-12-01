import csv
import hashlib
import io
import json
from decimal import Decimal, ROUND_HALF_UP
from pathlib import Path
from zipfile import ZipFile


root = Path(__file__).resolve().parents[1]
lookup = root / "data/lookup"
usda_path = root / "workspace/downloads/FoodData_Central_sr_legacy_food_csv_2018-04.zip"
tfda_path = root / "workspace/food-lookup-research/tfda-nutrition.zip"
usda_fields = {"1004": ("Total lipid (fat)", "FatHundredths"),
               "1005": ("Carbohydrate, by difference", "CarbohydrateHundredths")}
tfda_fields = {"粗脂肪": "FatHundredths", "總碳水化合物": "CarbohydrateHundredths"}


def add_value(values, source_id, field, raw, *, allow_out_of_range=False):
    key = (source_id, field)
    if key in values:
        raise ValueError("重复来源编号和营养素：" + repr(key))
    text = (raw or "").strip()
    amount = Decimal(text) if text else None
    if amount is not None and (not amount.is_finite() or not 0 <= amount <= 100):
        if not allow_out_of_range or not amount.is_finite():
            raise ValueError(f"官方营养数值超出范围 {key}: {text}")
        print(f"TFDA leave unknown {source_id} {field} {text}")
        amount = None
    values[key] = None if amount is None else int((amount * 100).quantize(Decimal("1"), rounding=ROUND_HALF_UP))


def usda_rows(archive, name):
    member, = (entry for entry in archive.namelist() if entry.rsplit("/", 1)[-1] == name)
    with archive.open(member) as stream:
        yield from csv.DictReader(io.TextIOWrapper(stream, encoding="utf-8-sig", newline=""))


usda_values = {}
with ZipFile(usda_path) as archive:
    definitions = {row["id"]: (row["name"], row["unit_name"]) for row in usda_rows(archive, "nutrient.csv")}
    for identifier, (name, _) in usda_fields.items():
        if definitions[identifier] != (name, "G"):
            raise ValueError("USDA 营养字段定义或单位不一致")
    for row in usda_rows(archive, "food_nutrient.csv"):
        if row["nutrient_id"] in usda_fields:
            add_value(usda_values, row["fdc_id"], usda_fields[row["nutrient_id"]][1], row["amount"])

tfda_values = {}
with ZipFile(tfda_path) as archive:
    with archive.open("20_5.json") as stream:
        for row in json.load(stream):
            if row["分析項"] in tfda_fields:
                if row["含量單位"].strip() != "g":
                    raise ValueError("TFDA 脂肪或碳水单位不一致")
                add_value(tfda_values, row["整合編號"], tfda_fields[row["分析項"]], row["每100克含量"], allow_out_of_range=True)

catalogs = []
for filename, archive_path, values in (("usda.json", usda_path, usda_values), ("tfda.json", tfda_path, tfda_values)):
    path = lookup / filename
    catalog = json.loads(path.read_bytes())
    with archive_path.open("rb") as stream:
        archive_hash = hashlib.file_digest(stream, "sha256").hexdigest().upper()
    if archive_hash != catalog["ArchiveSha256"].upper():
        raise ValueError("官方原档与现有热量目录的来源哈希不一致")
    foods = {}
    for food in catalog["Foods"]:
        source_id = food["SourceId"]
        fields = ("FatHundredths", "CarbohydrateHundredths")
        nutrition = {field: values.get((source_id, field)) for field in fields}
        foods[source_id] = {field: amount for field, amount in nutrition.items() if amount is not None} or None
    catalogs.append({"Provider": catalog["Provider"], "NutritionVersion": catalog["Version"], "ArchiveSha256": archive_hash,
                     "CatalogSha256": hashlib.sha256(path.read_bytes()).hexdigest().upper(), "Foods": foods})
    print(filename, "fat", sum(value is not None and "FatHundredths" in value for value in foods.values()),
          "carbohydrate", sum(value is not None and "CarbohydrateHundredths" in value for value in foods.values()))

target = lookup / "fat-carbs.json"
target.write_text(json.dumps({"FormatVersion": 1, "Version": "fat-carbs-2026-12-01.1", "Catalogs": catalogs},
                             ensure_ascii=False, separators=(",", ":")), encoding="utf-8")
print("fat-carbs.json SHA256", hashlib.sha256(target.read_bytes()).hexdigest().upper())
