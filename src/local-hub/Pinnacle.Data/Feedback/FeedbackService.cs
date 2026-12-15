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

using System.Security.Cryptography;
using System.Text;
using Npgsql;
using Pinnacle.Domain.Security;

namespace Pinnacle.Data.Feedback;

public sealed record SubmitOrderFeedbackInput(
    Guid OutletId,
    Guid OrderId,
    string OrderFeedbackToken,
    int OverallRating,
    int FoodRating,
    int ServiceRating,
    int AmbienceRating,
    int ValueRating,
    string PrivateComment,
    Guid? CaptainUserId = null,
    Guid? ShiftId = null);

public sealed record FeedbackSubmissionResponse(
    Guid FeedbackId,
    string GoogleReviewUrl,
    bool ServiceRecoveryAlertRaised,
    string RecoveryStatus);

/// <summary>
/// Section 10.10 Feedback &amp; Google Business Profile Service enforcing strictly ZERO review gating
/// and real-time service recovery alerts for low ratings (&lt;= configured threshold, default 3).
/// </summary>
public sealed class FeedbackService
{
    private readonly string _connectionString;
    private readonly byte[] _feedbackTokenSecret32;

    public FeedbackService(string connectionString, byte[] feedbackTokenSecret32)
    {
        if (feedbackTokenSecret32.Length < 32) throw new ArgumentException("Feedback HMAC key must be 32 bytes.", nameof(feedbackTokenSecret32));
        _connectionString = connectionString;
        _feedbackTokenSecret32 = feedbackTokenSecret32;
    }

    public async Task ConfigureOutletGooglePlaceAsync(
        Guid outletId,
        string googlePlaceId,
        int lowRatingThreshold = 3,
        CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            @"INSERT INTO public.outlet_feedback_config (outlet_id, google_place_id, low_rating_alert_threshold, enabled, updated_at_utc)
              VALUES (@oid, @gpid, @thr, TRUE, NOW())
              ON CONFLICT (outlet_id) DO UPDATE SET
                google_place_id = EXCLUDED.google_place_id,
                low_rating_alert_threshold = EXCLUDED.low_rating_alert_threshold,
                enabled = TRUE,
                updated_at_utc = NOW();",
            conn);
        cmd.Parameters.AddWithValue("oid", outletId);
        cmd.Parameters.AddWithValue("gpid", googlePlaceId.Trim());
        cmd.Parameters.AddWithValue("thr", lowRatingThreshold);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public string IssueOrderFeedbackToken(Guid outletId, Guid orderId)
    {
        using var hmac = new HMACSHA256(_feedbackTokenSecret32);
        var mac = hmac.ComputeHash(Encoding.UTF8.GetBytes($"{outletId:D}:{orderId:D}"));
        return Convert.ToHexString(mac).ToLowerInvariant();
    }

    public static string BuildGoogleReviewUrl(string googlePlaceId) =>
        $"https://search.google.com/local/writereview?placeid={Uri.EscapeDataString(googlePlaceId)}";

    public async Task<FeedbackSubmissionResponse> SubmitOrderFeedbackAsync(
        SubmitOrderFeedbackInput input,
        CancellationToken ct = default)
    {
        if (input.OverallRating < 1 || input.OverallRating > 5)
        {
            throw new ArgumentOutOfRangeException(nameof(input.OverallRating), "Rating must be 1 to 5.");
        }

        var expectedToken = IssueOrderFeedbackToken(input.OutletId, input.OrderId);
        if (!CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(expectedToken),
            Encoding.ASCII.GetBytes(input.OrderFeedbackToken ?? string.Empty)))
        {
            throw new UnauthorizedAccessException("INVALID_FEEDBACK_TOKEN: Valid signed order feedback token required.");
        }

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);

        string placeId;
        int threshold;
        await using (var cfgCmd = new NpgsqlCommand(
            "SELECT google_place_id, low_rating_alert_threshold FROM public.outlet_feedback_config WHERE outlet_id = @oid AND enabled = TRUE;",
            conn))
        {
            cfgCmd.Parameters.AddWithValue("oid", input.OutletId);
            await using var r = await cfgCmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) throw new InvalidOperationException("Feedback config not configured for outlet.");
            placeId = r.GetString(0);
            threshold = r.GetInt32(1);
        }

        // Critical Mandate: NEVER gate or alter Google Review URL based on star rating!
        var unobstructedGoogleUrl = BuildGoogleReviewUrl(placeId);

        var isLowRating = input.OverallRating <= threshold;
        var recoveryStatus = isLowRating ? "PENDING" : "NONE";
        var feedbackId = UuidV7.NewGuid();

        await using var insCmd = new NpgsqlCommand(
            @"INSERT INTO public.customer_feedback
              (feedback_id, outlet_id, order_id, overall_rating, food_rating, service_rating, ambience_rating, value_rating,
               private_comment, captain_user_id, shift_id, recovery_status)
              VALUES (@fid, @oid, @ord, @ov, @fd, @sv, @am, @vl, @cmt, @cap, @shf, @rec);",
            conn);
        insCmd.Parameters.AddWithValue("fid", feedbackId);
        insCmd.Parameters.AddWithValue("oid", input.OutletId);
        insCmd.Parameters.AddWithValue("ord", input.OrderId);
        insCmd.Parameters.AddWithValue("ov", input.OverallRating);
        insCmd.Parameters.AddWithValue("fd", input.FoodRating);
        insCmd.Parameters.AddWithValue("sv", input.ServiceRating);
        insCmd.Parameters.AddWithValue("am", input.AmbienceRating);
        insCmd.Parameters.AddWithValue("vl", input.ValueRating);
        insCmd.Parameters.AddWithValue("cmt", input.PrivateComment ?? string.Empty);
        insCmd.Parameters.AddWithValue("cap", (object?)input.CaptainUserId ?? DBNull.Value);
        insCmd.Parameters.AddWithValue("shf", (object?)input.ShiftId ?? DBNull.Value);
        insCmd.Parameters.AddWithValue("rec", recoveryStatus);

        try
        {
            await insCmd.ExecuteNonQueryAsync(ct);
        }
        catch (PostgresException ex) when (ex.SqlState == "23505")
        {
            throw new InvalidOperationException("DUPLICATE_ORDER_FEEDBACK_BLOCKED: Feedback already submitted for this order.", ex);
        }

        return new FeedbackSubmissionResponse(feedbackId, unobstructedGoogleUrl, isLowRating, recoveryStatus);
    }

    public async Task ResolveRecoveryAsync(Guid outletId, Guid feedbackId, string status, string notes, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            "UPDATE public.customer_feedback SET recovery_status = @st, recovery_notes = @nt WHERE outlet_id = @oid AND feedback_id = @fid;",
            conn);
        cmd.Parameters.AddWithValue("st", status);
        cmd.Parameters.AddWithValue("nt", notes);
        cmd.Parameters.AddWithValue("oid", outletId);
        cmd.Parameters.AddWithValue("fid", feedbackId);
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
