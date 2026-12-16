/*
 * Copyright (c) 2026 PINNACLE Software Technologies Pvt. Ltd. All Rights Reserved.
 * Proprietary and Confidential. This software, including its native executables, source code, database schemas,
 * Protobuf protocols, hardware driver abstractions, UI/UX designs, icons, documentation, and cryptographic
 * licensing mechanisms ("PINNACLE Platform"), is protected under applicable national copyright laws (including the
 * Indian Copyright Act, 1957, the U.S. Copyright Act / DMCA, and international treaties under the Berne
 * Convention and WIPO).
 *
 * Strict Prohibitions: Except as explicitly authorized in a signed commercial license agreement with PINNACLE,
 * no party may copy, reproduce, distribute, sublicense, rent, lease, decompile, disassemble, reverse-engineer,
 * bypass licensing/TPM/Ed25519 protections, scrape protocols, or create derivative works from any part of the
 * PINNACLE Platform. Unauthorized use, piracy, or infringement will be prosecuted to the fullest extent of civil and
 * criminal law.
 */

using System.Globalization;
using System.Text;

namespace Pinnacle.Data.Importing;

public sealed record MenuBulkRow(
    string Sku,
    string Name,
    string Category,
    long PriceMinor,
    int TaxRateBps,
    string HsnSacCode,
    string DietaryTag,
    IReadOnlyList<string> Allergens,
    string KitchenStation,
    bool IsAvailable,
    Guid? ItemId = null);

public sealed record MenuCsvParseResult(
    IReadOnlyList<MenuBulkRow> ValidRows,
    IReadOnlyList<ImportValidationError> Errors);

/// <summary>
/// Shared RFC-4180 CSV and Excel-TSV parser/formatter for restaurant bulk menu upload, download, edit, and removal.
/// Supports human-friendly decimal prices (price_major / price) as well as integer price_minor (paise/cents).
/// </summary>
public static class MenuBulkCsvCodec
{
    public const string CanonicalCsvHeader =
        "sku,name,category,price_major,price_minor,tax_rate_percent,hsn_sac_code,dietary_tag,allergens,kitchen_station,is_available,item_id";

    public static MenuCsvParseResult ParseMenuSpreadsheet(string rawContent)
    {
        if (string.IsNullOrWhiteSpace(rawContent))
        {
            return new MenuCsvParseResult([], [new(0, "EMPTY_SPREADSHEET", "Uploaded CSV/TSV file is empty.")]);
        }

        var normalized = rawContent.TrimStart('\uFEFF').Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var rawLines = normalized.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var lines = new List<string>(rawLines.Length);
        foreach (var l in rawLines)
        {
            if (!string.IsNullOrWhiteSpace(l))
            {
                lines.Add(l);
            }
        }

        if (lines.Count < 2)
        {
            return new MenuCsvParseResult([], [new(1, "NO_DATA_ROWS", "Include a header row followed by at least one menu item row.")]);
        }

        char delimiter = lines[0].Contains('\t', StringComparison.Ordinal) ? '\t' : ',';
        var headerCells = ParseDelimitedLine(lines[0], delimiter);
        var colMap = BuildColumnIndexMap(headerCells);

        var validRows = new List<MenuBulkRow>();
        var errors = new List<ImportValidationError>();
        var seenSkus = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (int i = 1; i < lines.Count; i++)
        {
            int lineNo = i + 1;
            var cols = ParseDelimitedLine(lines[i], delimiter);

            var sku = ReadCell(cols, colMap, ["sku", "item_code", "code"], 0);
            var name = ReadCell(cols, colMap, ["name", "item_name", "title", "dish_name"], 1);
            if (string.IsNullOrWhiteSpace(sku))
            {
                errors.Add(new(lineNo, "DUPLICATE_OR_EMPTY_KEY", $"Row {lineNo}: SKU is required."));
                continue;
            }
            if (!seenSkus.Add(sku))
            {
                errors.Add(new(lineNo, "DUPLICATE_OR_EMPTY_KEY", $"Row {lineNo}: Duplicate SKU '{sku}' in upload."));
                continue;
            }
            if (string.IsNullOrWhiteSpace(name))
            {
                errors.Add(new(lineNo, "EMPTY_ITEM_NAME", $"Row {lineNo}: Item name is required for SKU '{sku}'."));
                continue;
            }

            if (!TryParsePriceMinor(cols, colMap, out long priceMinor))
            {
                errors.Add(new(lineNo, "INVALID_MENU_PRICE", $"Row {lineNo}: Provide a valid non-negative price (price_major or price_minor)."));
                continue;
            }

            var category = ReadCell(cols, colMap, ["category", "category_name", "section"], -1);
            if (string.IsNullOrWhiteSpace(category)) category = "Mains";

            var taxRateBps = ParseTaxRateBps(cols, colMap);
            var hsnSac = ReadCell(cols, colMap, ["hsn_sac_code", "hsn", "sac", "tax_code"], -1);
            if (string.IsNullOrWhiteSpace(hsnSac)) hsnSac = "996331";

            // Legacy 4-column support: sku,name,price_minor,dietary_tag
            int legacyDietaryIdx = !colMap.ContainsKey("category") && !colMap.ContainsKey("price_major") ? 3 : -1;
            var dietaryTag = ReadCell(cols, colMap, ["dietary_tag", "dietary_type", "diet", "tag"], legacyDietaryIdx);
            if (string.IsNullOrWhiteSpace(dietaryTag)) dietaryTag = "VEG";
            dietaryTag = dietaryTag.Trim().ToUpperInvariant().Replace('-', '_').Replace(' ', '_');

            var allergensRaw = ReadCell(cols, colMap, ["allergens", "allergen_tags"], -1);
            var allergens = string.IsNullOrWhiteSpace(allergensRaw)
                ? Array.Empty<string>()
                : allergensRaw.Split([';', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            var station = ReadCell(cols, colMap, ["kitchen_station", "station"], -1);
            if (string.IsNullOrWhiteSpace(station)) station = "Main Kitchen";

            var availRaw = ReadCell(cols, colMap, ["is_available", "available", "in_stock"], -1);
            bool isAvailable = ParseBoolOrDefault(availRaw, defaultValue: true);

            var idRaw = ReadCell(cols, colMap, ["item_id", "id", "record_id"], -1);
            Guid? itemId = Guid.TryParse(idRaw, out var parsedId) ? parsedId : null;

            validRows.Add(new MenuBulkRow(
                sku.Trim(),
                name.Trim(),
                category.Trim(),
                priceMinor,
                taxRateBps,
                hsnSac.Trim(),
                dietaryTag,
                allergens,
                station.Trim(),
                isAvailable,
                itemId));
        }

        return new MenuCsvParseResult(validRows, errors);
    }

    public static IReadOnlyList<string> ParseSkuRemovalList(string rawContent)
    {
        if (string.IsNullOrWhiteSpace(rawContent))
        {
            return [];
        }

        var normalized = rawContent.TrimStart('\uFEFF').Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var lines = normalized.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (lines.Length == 0) return result;

        char delim = lines[0].Contains('\t', StringComparison.Ordinal) ? '\t' : ',';
        var firstCells = ParseDelimitedLine(lines[0], delim);
        int skuIdx = 0;
        bool hasHeader = false;
        for (int c = 0; c < firstCells.Count; c++)
        {
            var h = firstCells[c].Trim().ToLowerInvariant();
            if (h is "sku" or "item_code" or "code")
            {
                skuIdx = c;
                hasHeader = true;
                break;
            }
        }

        for (int i = hasHeader ? 1 : 0; i < lines.Length; i++)
        {
            var tokens = lines[i].Contains(',') || lines[i].Contains('\t')
                ? ParseDelimitedLine(lines[i], delim)
                : new List<string>(lines[i].Split([';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

            if (hasHeader)
            {
                if (skuIdx < tokens.Count && !string.IsNullOrWhiteSpace(tokens[skuIdx]))
                {
                    var s = tokens[skuIdx].Trim();
                    if (seen.Add(s)) result.Add(s);
                }
            }
            else
            {
                foreach (var t in tokens)
                {
                    var s = t.Trim();
                    if (!string.IsNullOrWhiteSpace(s) && seen.Add(s)) result.Add(s);
                }
            }
        }

        return result;
    }

    public static string FormatMenuCsv(IEnumerable<MenuBulkRow> rows, bool includeUtf8Bom = true)
    {
        var sb = new StringBuilder();
        if (includeUtf8Bom) sb.Append('\uFEFF');
        sb.AppendLine(CanonicalCsvHeader);

        foreach (var r in rows)
        {
            var priceMajor = (r.PriceMinor / 100.0m).ToString("0.00", CultureInfo.InvariantCulture);
            var taxPct = (r.TaxRateBps / 100.0m).ToString("0.##", CultureInfo.InvariantCulture);
            var allergens = string.Join(';', r.Allergens);
            var fields = new[]
            {
                EscapeCsv(r.Sku),
                EscapeCsv(r.Name),
                EscapeCsv(r.Category),
                EscapeCsv(priceMajor),
                r.PriceMinor.ToString(CultureInfo.InvariantCulture),
                EscapeCsv(taxPct),
                EscapeCsv(r.HsnSacCode),
                EscapeCsv(r.DietaryTag),
                EscapeCsv(allergens),
                EscapeCsv(r.KitchenStation),
                r.IsAvailable ? "true" : "false",
                r.ItemId?.ToString() ?? string.Empty
            };
            sb.AppendLine(string.Join(',', fields));
        }

        return sb.ToString();
    }

    public static string FormatSampleTemplateCsv()
    {
        var samples = new[]
        {
            new MenuBulkRow("PAN-01", "Smoked Paneer Tikka", "Starters", 34500, 500, "996331", "VEG", ["CONTAINS_DAIRY", "CASHEW_TRACES"], "Tandoor", true),
            new MenuBulkRow("BIR-02", "Hyderabadi Dum Biryani", "Mains", 42000, 500, "996331", "NON_VEG", [], "Handi Kitchen", true),
            new MenuBulkRow("DRK-01", "Classic Masala Chai", "Beverages", 9500, 500, "996331", "VEG", ["CONTAINS_DAIRY"], "Beverage Bar", true)
        };
        return FormatMenuCsv(samples, includeUtf8Bom: true);
    }

    public static List<string> ParseDelimitedLine(string line, char delimiter)
    {
        var cells = new List<string>();
        var current = new StringBuilder();
        bool inQuotes = false;

        for (int i = 0; i < line.Length; i++)
        {
            char ch = line[i];
            if (delimiter == ',' && ch == '"')
            {
                if (inQuotes && i + 1 < line.Length && line[i + 1] == '"')
                {
                    current.Append('"');
                    i++;
                }
                else
                {
                    inQuotes = !inQuotes;
                }
            }
            else if (ch == delimiter && !inQuotes)
            {
                cells.Add(current.ToString().Trim());
                current.Clear();
            }
            else
            {
                current.Append(ch);
            }
        }

        cells.Add(current.ToString().Trim());
        return cells;
    }

    private static string EscapeCsv(string value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        if (value.Contains(',', StringComparison.Ordinal) || value.Contains('"', StringComparison.Ordinal) || value.Contains('\n', StringComparison.Ordinal))
        {
            return $"\"{value.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
        }
        return value;
    }

    private static Dictionary<string, int> BuildColumnIndexMap(List<string> headers)
    {
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < headers.Count; i++)
        {
            var key = headers[i].Trim().ToLowerInvariant().Replace(' ', '_').Replace('-', '_');
            if (!string.IsNullOrWhiteSpace(key) && !map.ContainsKey(key))
            {
                map[key] = i;
            }
        }
        return map;
    }

    private static string ReadCell(List<string> cols, Dictionary<string, int> colMap, string[] aliases, int fallbackIndex)
    {
        foreach (var alias in aliases)
        {
            if (colMap.TryGetValue(alias, out int idx) && idx >= 0 && idx < cols.Count)
            {
                return cols[idx].Trim();
            }
        }

        if (fallbackIndex >= 0 && fallbackIndex < cols.Count)
        {
            return cols[fallbackIndex].Trim();
        }

        return string.Empty;
    }

    private static bool TryParsePriceMinor(List<string> cols, Dictionary<string, int> colMap, out long priceMinor)
    {
        priceMinor = 0;
        var minorStr = ReadCell(cols, colMap, ["price_minor", "unit_price_minor", "base_price_minor"], -1);
        if (!string.IsNullOrWhiteSpace(minorStr) &&
            long.TryParse(minorStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsedMinor))
        {
            if (parsedMinor < 0) return false;
            priceMinor = parsedMinor;
            return true;
        }

        var majorStr = ReadCell(cols, colMap, ["price_major", "price", "rate", "unit_price"], -1);
        if (!string.IsNullOrWhiteSpace(majorStr))
        {
            majorStr = majorStr.Replace("₹", string.Empty, StringComparison.Ordinal).Replace("$", string.Empty, StringComparison.Ordinal).Trim();
            if (decimal.TryParse(majorStr, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal parsedMajor))
            {
                if (parsedMajor < 0) return false;
                priceMinor = (long)Math.Round(parsedMajor * 100m, MidpointRounding.AwayFromZero);
                return true;
            }
            return false;
        }

        // Legacy fallback col 2 -> integer price_minor or decimal
        if (cols.Count > 2)
        {
            if (long.TryParse(cols[2].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long legacyMinor))
            {
                if (legacyMinor < 0) return false;
                priceMinor = legacyMinor;
                return true;
            }
        }

        return false;
    }

    private static int ParseTaxRateBps(List<string> cols, Dictionary<string, int> colMap)
    {
        var bpsStr = ReadCell(cols, colMap, ["tax_rate_bps"], -1);
        if (int.TryParse(bpsStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out int bps) && bps >= 0 && bps <= 10000)
        {
            return bps;
        }

        var pctStr = ReadCell(cols, colMap, ["tax_rate_percent", "gst_percent", "tax_percent", "tax"], -1);
        if (decimal.TryParse(pctStr.Replace("%", string.Empty, StringComparison.Ordinal).Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out decimal pct) &&
            pct >= 0 && pct <= 100)
        {
            return (int)Math.Round(pct * 100m, MidpointRounding.AwayFromZero);
        }

        return 500;
    }

    private static bool ParseBoolOrDefault(string raw, bool defaultValue)
    {
        if (string.IsNullOrWhiteSpace(raw)) return defaultValue;
        return raw.Trim().ToLowerInvariant() switch
        {
            "1" or "true" or "yes" or "y" or "available" or "active" => true,
            "0" or "false" or "no" or "n" or "86" or "unavailable" or "inactive" => false,
            _ => defaultValue
        };
    }
}
