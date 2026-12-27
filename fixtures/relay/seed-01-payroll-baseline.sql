-- Payroll, 2026-12-01 UTC, west site. Central revisions 1 to 10, one per workstation. Entirely fictional.
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
SET NOCOUNT ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

INSERT cipherazzi.metadata (id, schema_version, revision, observation_revision, database_id)
VALUES (1, 6, 10, 10, '5b0c7e52-1f0e-4d1c-9a57-c0fe00000001');

DECLARE @midnight bigint = 1796083200000000; -- 2026-12-01T00:00:00Z in Unix microseconds
DECLARE @second bigint = 1000000;

DECLARE @flows TABLE (
    n int PRIMARY KEY, computer nvarchar(16), run_id nvarchar(128), first_us bigint, group_name nvarchar(64) NULL,
    group_id int NULL, confirmed bit, event_id nvarchar(128));
INSERT @flows (n, first_us, group_name, group_id, confirmed) VALUES
    (11, @midnight + 29112 * @second + 104211, N'X25519MLKEM768', 4588, 1),
    (12, @midnight + 29860 * @second + 350007, N'X25519MLKEM768', 4588, 1),
    (13, @midnight + 32523 * @second + 78,     N'X25519MLKEM768', 4588, 1),
    (14, @midnight + 35091 * @second + 900450, N'X25519MLKEM768', 4588, 1),
    (15, @midnight + 37800 * @second + 1,      N'X25519MLKEM768', 4588, 1),
    (16, @midnight + 40347 * @second + 512340, N'X25519MLKEM768', 4588, 0),
    (17, @midnight + 54000 * @second,          N'X25519',         29,   0),
    (18, @midnight + 46869 * @second + 640128, N'X25519',         29,   1),
    (19, @midnight + 51633 * @second + 281999, N'X25519',         29,   1),
    (20, @midnight + 60485 * @second + 777777, NULL,              NULL, 0);
UPDATE @flows SET
    computer = CONCAT(N'ws-0', n),
    run_id = CONCAT(@midnight + 21600 * @second, N'-', 7000 + n, N'-', 510000 + n),
    event_id = LOWER(CONVERT(varchar(64), HASHBYTES('SHA2_256', CONCAT('cove-relay-fixture|event|', n)), 2));

INSERT cipherazzi.capture_sessions (id, computer_name, started_us, updated_us, packets, bytes, capture_lost, truncated, observations, active_flows, change_revision)
SELECT run_id, computer, @midnight + 21600 * @second, @midnight + 86370 * @second, 18000 + n, 640 * (18000 + n),
    IIF(n = 20, 3, 0), IIF(n = 20, 1, 0), 1, 1, n - 10
FROM @flows;

DECLARE @leaf nvarchar(128) = LOWER(CONVERT(varchar(64), HASHBYTES('SHA2_256', 'cove-relay-fixture|certificate|payroll'), 2));
INSERT cipherazzi.certificates (sha256, metadata_json, change_revision)
VALUES (@leaf, CONCAT(N'{"decode_status":"Decoded","subject":"C=US, O=\"Example, Inc.\", CN=payroll.example.test",',
    N'"issuer":"O=Example Trust, CN=Example Issuing CA 1","serial":"1000000000000001","signature_algorithm":"sha256RSA",',
    N'"public_key_type":"RSA","public_key_bits":3072,"public_key_class":"Classical","not_before_us":1788220800000000,',
    N'"not_after_us":1819756800000000,"dns_names":["payroll.example.test"]}'), 1);

INSERT cipherazzi.connections (run_id, flow_id, first_us, last_us, source_address, source_port, destination_address, destination_port,
    tls_version, tls_name, cipher_id, cipher_name, sni, source_pid, source_process, source_path, group_name, group_class,
    encryption, key_bits, authentication, handshake_confirmation, crypto_json, change_revision)
SELECT run_id, 1, first_us, first_us + 2 * @second + 125, CONCAT(N'192.0.2.', n), 50001, N'198.51.100.20', 443,
    772, N'TLS 1.3', 4866, N'TLS_AES_256_GCM_SHA384', N'payroll.example.test', 6000 + n, N'java.exe',
    N'C:\Program Files\Payroll Client\bin\java.exe', ISNULL(group_name, N''),
    CASE group_id WHEN 4588 THEN N'Hybrid' WHEN 29 THEN N'Classical' END,
    N'AES-256-GCM', 256, N'Encrypted; unknown', IIF(confirmed = 1, N'Endpoint confirmed completion', N'Not confirmed by endpoint'),
    CONCAT('{"transport":"TCP","evidence_source":"Packet","offered_groups":"', IIF(group_id = 4588, 'X25519MLKEM768, X25519, secp256r1', 'X25519, secp256r1'), '"',
        IIF(group_id IS NULL, '', CONCAT(',"selected_group_id":', group_id)),
        ',"handshake_confirmation":"', IIF(confirmed = 1, 'Endpoint confirmed completion', 'Not confirmed by endpoint'), '"',
        IIF(confirmed = 1, CONCAT(',"endpoint_confirmations":[{"event_id":"', event_id,
            '","provider":"Payroll client TLS reporter","observation":"handshake","local_role":"Client","success":true,"peer_verified":1}]'), ''), '}'),
    n - 10
FROM @flows ORDER BY n;

INSERT cipherazzi.endpoint_events (id, run_id, timestamp_us, provider, result, pid, peer, port, protocol, cipher, detail_json, change_revision)
SELECT event_id, run_id, first_us + 42000, N'Payroll client TLS reporter', N'Endpoint reported handshake completion', 6000 + n,
    N'payroll.example.test', 443, N'TLS 1.3', N'TLS_AES_256_GCM_SHA384',
    CONCAT(N'{"schema":"cipherazzi.endpoint/1","transport":"TCP","role":"client","success":true,"peer_verified":1,"group_id":', group_id,
        N',"signature_scheme":2052,"server_certificates":["', @leaf, N'"],"client_certificates":[],"matched_run_id":"', run_id, N'","matched_flow_id":1}'),
    n - 10
FROM @flows WHERE confirmed = 1;

INSERT cipherazzi.endpoint_certificates (event_id, sha256) SELECT event_id, @leaf FROM @flows WHERE confirmed = 1;

COMMIT;
