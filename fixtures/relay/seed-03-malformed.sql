-- Central revision 12: rows that a correct Relay would not write, and planted values that must never leave the
-- database. Run after seed-01 (seed-02 is optional). The markers are not credentials.
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
SET NOCOUNT ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

DECLARE @revision bigint = 12, @t bigint = 1796140800000000;
UPDATE cipherazzi.metadata SET revision = @revision WHERE id = 1;

INSERT cipherazzi.capture_sessions (id, computer_name, started_us, updated_us, packets, change_revision) VALUES
    (N'run-malformed', N'ws-090', @t, @t, 1, @revision),
    (N'run-no-computer', N'', @t, @t, 1, @revision),               -- missing value
    (N'run-negative-counter', N'ws-091', @t, @t, -5, @revision);   -- out of range

INSERT cipherazzi.connections (run_id, flow_id, first_us, last_us, source_address, source_port, destination_address, destination_port,
    tls_name, sni, certificate_sha256, detail, source_account, crypto_json, change_revision) VALUES
    -- Accepted: planted values sit in a column and in JSON properties that are not on the allowlist.
    (N'run-malformed', 1, @t, @t, N'192.0.2.90', 50001, N'198.51.100.20', 443, N'TLS 1.3', N'markers.example.test', N'',
        N'PLANTED-NEVER-EMIT-column', N'PLANTED-NEVER-EMIT-account',
        '{"transport":"TCP","offered_groups":"X25519","traffic_material":"PLANTED-NEVER-EMIT-json","endpoint_confirmations":[{"success":true,"note":"PLANTED-NEVER-EMIT-nested"}]}', @revision),
    -- Rejected.
    (N'run-malformed', 2, @t, @t, N'192.0.2.90', 70123, N'198.51.100.20', 443, N'TLS 1.3', N'', N'', N'', N'', '{}', @revision),
    (N'run-malformed', 3, @t, @t, N'192.0.2.90', 50003, N'198.51.100.20', 443, N'TLS 1.3', N'', N'BAD-VALUE-fingerprint', N'', N'', '{}', @revision),
    (N'run-malformed', 4, @t, @t, N'192.0.2.90', 50004, N'198.51.100.20', 443, N'TLS 1.3', N'', N'', N'', N'',
        '{"transport":"TCP","transport":"BAD-VALUE-duplicate"}', @revision),
    (N'run-malformed', 5, @t, @t, N'192.0.2.90', 50005, N'198.51.100.20', 443, N'TLS 1.3', N'', N'', N'', N'',
        '{"transport":{"note":"PLANTED-NEVER-EMIT-object"}}', @revision),
    (N'run-no-computer', 1, @t, @t, N'192.0.2.92', 50006, N'198.51.100.20', 443, N'TLS 1.3', N'', N'', N'', N'', '{}', @revision),
    -- Accepted with reasons: the metadata is not JSON, but the columns are sound.
    (N'run-malformed', 6, @t, @t, N'192.0.2.90', 50007, N'198.51.100.20', 443, N'TLS 1.3', N'', N'', N'', N'', 'PLANTED-NEVER-EMIT-not-json', @revision);

INSERT cipherazzi.endpoint_events (id, run_id, timestamp_us, provider, result, detail_json, change_revision) VALUES
    (N'event-unknown-chain', N'run-malformed', @t, N'Example provider', N'Endpoint reported handshake completion',
        N'{"success":true,"note":"PLANTED-NEVER-EMIT-event"}', @revision),
    (N'event-mistyped', N'run-malformed', @t, N'Example provider', N'Endpoint reported handshake completion',
        N'{"success":"BAD-VALUE-success"}', @revision);

DECLARE @good nvarchar(128) = LOWER(CONVERT(varchar(64), HASHBYTES('SHA2_256', 'cove-relay-fixture|certificate|planted'), 2));
INSERT cipherazzi.certificates (sha256, metadata_json, der, change_revision) VALUES
    (@good, N'{"subject":"CN=markers.example.test","issuer":"CN=Example Issuing CA 1","extension":"PLANTED-NEVER-EMIT-metadata"}',
        CONVERT(varbinary(max), 'PLANTED-NEVER-EMIT-der'), @revision),
    (N'BAD-VALUE-certificate', N'{}', 0x, @revision);

-- The report above does not say in which chain it saw the certificate, so the use cannot be given a role.
INSERT cipherazzi.endpoint_certificates (event_id, sha256) VALUES (N'event-unknown-chain', @good);
INSERT cipherazzi.connection_certificates (run_id, flow_id, role, chain_index, sha256, change_revision) VALUES
    (N'run-malformed', 1, N'server', 0, @good, @revision),
    (N'run-malformed', 1, N'BAD-VALUE-role', 0, @good, @revision);

COMMIT;
