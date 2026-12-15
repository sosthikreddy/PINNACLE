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

namespace Pinnacle.Domain.Tax;

public sealed record TaxComponentRule(string Code, string DisplayName, int RateBps);

public sealed record TaxRuleGroup(
    string TaxGroupId,
    bool IsCompositionEmbedded,
    IReadOnlyList<TaxComponentRule> Components);

public sealed record TaxCalculationLineInput(
    string ItemName,
    string HsnSacCode,
    int Quantity,
    long UnitPriceMinor,
    long LineDiscountMinor,
    bool IsTaxInclusive,
    TaxRuleGroup TaxGroup);

public sealed record TaxComponentAmount(string Code, string DisplayName, int RateBps, long TaxMinor);

public sealed record ComputedTaxLine(
    string ItemName,
    string HsnSacCode,
    int Quantity,
    long UnitPriceMinor,
    long TaxableMinor,
    long DiscountMinor,
    long TaxTotalMinor,
    long LineGrossTotalMinor,
    IReadOnlyList<TaxComponentAmount> Components);

public sealed record FiscalSignContext(
    Guid TenantId,
    Guid OutletId,
    string InvoiceNumber,
    string JurisdictionPackId,
    long GrandTotalMinor,
    long TaxTotalMinor,
    string InvoiceHashSha256,
    DateTimeOffset IssuedAtUtc);

public sealed record FiscalSignatureResult(string SignerName, string FiscalPayload);

public interface IFiscalSigner
{
    Task<FiscalSignatureResult> SignFiscalInvoiceAsync(FiscalSignContext context, CancellationToken ct = default);
}

public sealed class SoftwareHashChainFiscalSigner : IFiscalSigner
{
    public Task<FiscalSignatureResult> SignFiscalInvoiceAsync(FiscalSignContext context, CancellationToken ct = default) =>
        Task.FromResult(new FiscalSignatureResult("PINNACLE_SOFTWARE_HASHCHAIN", context.InvoiceHashSha256));
}

/// <summary>
/// Deterministic integer-minor-unit inclusive & exclusive multi-tier jurisdiction tax calculator.
/// </summary>
public static class JurisdictionTaxEngine
{
    public static ComputedTaxLine ComputeLine(TaxCalculationLineInput input)
    {
        if (input.Quantity <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(input.Quantity), "Quantity must be positive.");
        }

        if (input.UnitPriceMinor < 0 || input.LineDiscountMinor < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(input), "Amounts cannot be negative.");
        }

        var rawLineAmount = checked(input.Quantity * input.UnitPriceMinor);
        var netInputAmount = checked(rawLineAmount - input.LineDiscountMinor);
        if (netInputAmount < 0)
        {
            throw new InvalidOperationException("Line discount cannot exceed line amount.");
        }

        if (input.TaxGroup.IsCompositionEmbedded || input.TaxGroup.Components.Count == 0)
        {
            return new ComputedTaxLine(
                input.ItemName,
                input.HsnSacCode,
                input.Quantity,
                input.UnitPriceMinor,
                netInputAmount,
                input.LineDiscountMinor,
                TaxTotalMinor: 0,
                LineGrossTotalMinor: netInputAmount,
                Array.Empty<TaxComponentAmount>());
        }

        var totalRateBps = input.TaxGroup.Components.Sum(c => c.RateBps);
        var componentAmounts = new List<TaxComponentAmount>(input.TaxGroup.Components.Count);

        if (!input.IsTaxInclusive)
        {
            long taxSum = 0;
            foreach (var comp in input.TaxGroup.Components)
            {
                var compTax = (long)Math.Round(
                    netInputAmount * (decimal)comp.RateBps / 10_000m,
                    MidpointRounding.AwayFromZero);
                taxSum = checked(taxSum + compTax);
                componentAmounts.Add(new TaxComponentAmount(comp.Code, comp.DisplayName, comp.RateBps, compTax));
            }

            return new ComputedTaxLine(
                input.ItemName,
                input.HsnSacCode,
                input.Quantity,
                input.UnitPriceMinor,
                netInputAmount,
                input.LineDiscountMinor,
                taxSum,
                checked(netInputAmount + taxSum),
                componentAmounts);
        }
        else
        {
            // Inclusive: back out exact taxable base so taxable + total_tax == netInputAmount
            var taxable = (long)Math.Round(
                netInputAmount * 10_000m / (10_000m + totalRateBps),
                MidpointRounding.AwayFromZero);
            var totalTax = netInputAmount - taxable;

            long allocated = 0;
            for (var i = 0; i < input.TaxGroup.Components.Count; i++)
            {
                var comp = input.TaxGroup.Components[i];
                long compTax;
                if (i == input.TaxGroup.Components.Count - 1)
                {
                    compTax = totalTax - allocated;
                }
                else
                {
                    compTax = totalRateBps == 0
                        ? 0
                        : (long)Math.Round(
                            totalTax * (decimal)comp.RateBps / totalRateBps,
                            MidpointRounding.AwayFromZero);
                    allocated += compTax;
                }

                componentAmounts.Add(new TaxComponentAmount(comp.Code, comp.DisplayName, comp.RateBps, compTax));
            }

            return new ComputedTaxLine(
                input.ItemName,
                input.HsnSacCode,
                input.Quantity,
                input.UnitPriceMinor,
                taxable,
                input.LineDiscountMinor,
                totalTax,
                netInputAmount,
                componentAmounts);
        }
    }
}
