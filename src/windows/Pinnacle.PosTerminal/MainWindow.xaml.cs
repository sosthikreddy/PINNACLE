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

using Microsoft.UI.Xaml;
using Pinnacle.Ui.ViewModels;

namespace Pinnacle.PosTerminal;

public sealed partial class MainWindow : Window
{
    public PosTerminalViewModel ViewModel { get; }

    public MainWindow()
    {
        ViewModel = new PosTerminalViewModel(new ETagFoodPhotoCache(new NullFoodPhotoTransport()));
        InitializeComponent();
    }

    private sealed class NullFoodPhotoTransport : IFoodPhotoTransport
    {
        public Task<(bool NotModified, string ETagSha256, byte[] Bytes)> FetchAsync(Guid mediaId, string profileKey, string? ifNoneMatchETag, CancellationToken ct = default) =>
            Task.FromResult((false, string.Empty, Array.Empty<byte>()));
    }
}
