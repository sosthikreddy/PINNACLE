# PINNACLE Mandatory Threat Model & Negative Verification Checklist (Section 8.3)

| # | Threat Vector | Primary Mitigation Layers | Automated Negative Test Suite | Status |
| --- | --- | --- | --- | --- |
| 1 | Stolen Windows/Android hardware | TPM 2.0 / DPAPI & Android StrongBox binding + instant CRL device revocation | `tests/security/` (`MtlsAndDevicePairingTests`), `src/android/` (`OwnerAppVerificationTest`) | `VERIFIED_END_TO_END` |
| 2 | Internal staff theft / account compromise | Hub-enforced RBAC/ABAC, 60s single-use Manager override tokens, Loss-Prevention Anomaly Engine | `tests/security/` (`RbacMatrixTests`), `src/android/` (`ManagerAppVerificationTest`) | `VERIFIED_END_TO_END` |
| 3 | Malicious cross-tenant API/DB crossover | Physical single-outlet DB + Cloud PostgreSQL `ENABLE` & `FORCE ROW LEVEL SECURITY` + `app.current_tenant_id` | `tests/security/` (`TenantIsolationTests`) | `VERIFIED_END_TO_END` |
| 4 | LAN MITM / rogue Wi-Fi snooping | Mandatory mTLS + TLS 1.3 issued by Outlet Private CA | `tests/security/` (`MtlsAndDevicePairingTests`) | `VERIFIED_END_TO_END` |
| 5 | Internet, LAN, or power loss mid-payment/service | UUIDv7 idempotency keys, PostgreSQL WAL Standby $<15\text{s}$ failover, Captain FIFO outbox | `tests/chaos/` (`FailoverDrillTests`), `src/android/` (`CaptainAppVerificationTest`) | `VERIFIED_END_TO_END` |
| 6 | Malicious Guest QR order or OTP flooding | Per-IP / per-token rate limiting (`429`), revocable session-bound table QR tokens | `tests/chaos/` (`RateLimitFloodTests`), `tests/security/` (`PiiAndCustomerAuthTests`) | `VERIFIED_END_TO_END` |
| 7 | Forged payment or aggregator webhooks | HMAC-SHA256 / Ed25519 signature validation + $<5\text{ min}$ replay window (`401/409`) | `tests/security/` (`WebhookSecurityTests` for Payment; Aggregator pending Step 5.1) | `PARTIAL_VERIFIED (Payments Verified)` |
| 8 | Rogue Platform Admin access | Zero standing access; Owner time-boxed Support Grant + live banner + local audit stream | `tests/security/` (`SupportBrokerTests`) | `VERIFIED_END_TO_END` |
| 9 | Ransomware targeting the local Hub PC | Argon2id + AES-256-GCM encrypted off-site/NAS backups + Recovery Kit + monthly sandbox restore drills | `tests/integration/` (`BackupRestoreDrillTests`) | `VERIFIED_END_TO_END` |
| 10 | Polyglot / malicious image uploads or EXIF GPS leakage | Magic-byte inspection (JPEG/PNG/WebP only), pixel/byte caps, 100% EXIF strip, local transcode | `tests/integration/` (`MenuMediaAndOrderTests`) | `VERIFIED_END_TO_END` |
| 11 | Employee proxy attendance fraud & phone-clock spoofing | 30s rotating HMAC-SHA256 QR + StrongBox single-device binding + Hub UTC timestamp | `tests/security/` (`AttendanceAntiProxyTests`), `src/android/` (`AttendanceAppVerificationTest`) | `VERIFIED_END_TO_END` |
| 12 | Unauthorized Biller Attendance QR abuse | Cashier/Biller default `403` + time-boxed biometrically signed Manager/Owner delegation grant | `tests/security/` (`AttendanceAntiProxyTests`) | `VERIFIED_END_TO_END` |
| 13 | Customer-to-Staff token privilege escalation | Physically isolated customer identity store & JWT `aud` claim (`pinnacle-customer` vs `pinnacle-staff`) | `tests/security/` (`PiiAndCustomerAuthTests`) | `VERIFIED_END_TO_END` |
| 14 | Khata credit-limit bypass & phone-farming discounts | `SERIALIZABLE` credit-limit check + Manager override + Loss-Prevention phone-farming alerts | `tests/integration/` (`KhataAccountingTests`, `PromotionsEBillAndFeedbackTests`) | `VERIFIED_END_TO_END` |
