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

using Pinnacle.Data.Importing;
using Pinnacle.Domain.Enums;
using Pinnacle.Domain.Security;
using Xunit;

namespace Pinnacle.SecurityTests;

public sealed class ImporterAccessSecurityTests
{
    [Fact]
    public async Task Negative_NonOwnerBlockedFromLegacyBulkImport_403()
    {
        var importer = new StagedLegacyImporterService("Host=127.0.0.1;Port=5432;Database=unused;Username=unused;");
        var outletId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var manager = new AuthorizationSubject(RbacPolicyEngine.StaffAudience, Guid.NewGuid(), tenantId, StaffRole.Manager, new HashSet<Guid> { outletId }, new HashSet<string>());
        var cashier = new AuthorizationSubject(RbacPolicyEngine.StaffAudience, Guid.NewGuid(), tenantId, StaffRole.Cashier, new HashSet<Guid> { outletId }, new HashSet<string>());

        var mgrDry = await importer.DryRunStageCsvAsync(manager, outletId, ImportDomain.Menu, "sku,name,price_minor,tag\nS1,Dosa,10000,VEG", DateTimeOffset.UtcNow);
        Assert.False(mgrDry.Allowed);
        Assert.Equal(403, mgrDry.HttpStatus);

        var cashierRollback = await importer.RollbackBatchAtomicallyAsync(cashier, outletId, Guid.NewGuid(), DateTimeOffset.UtcNow);
        Assert.False(cashierRollback.RolledBack);
        Assert.Equal(403, cashierRollback.HttpStatus);
    }
}
