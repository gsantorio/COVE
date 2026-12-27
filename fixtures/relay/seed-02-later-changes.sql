-- One later Relay transfer, central revision 11. Run after seed-01.
--   ws-016: the flow is updated and an endpoint report now confirms it.
--   ws-012: a session heartbeat only.
--   ws-011: a new TLS 1.2 flow with client and server chains, a new SSH flow, and a report with no matching flow.
--           Its session row is left at revision 1, so it is only a parent of changed rows.
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
SET NOCOUNT ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

DECLARE @revision bigint = 11, @second bigint = 1000000;
UPDATE cipherazzi.metadata SET revision = @revision, observation_revision = @revision WHERE id = 1;

UPDATE cipherazzi.capture_sessions SET packets += 500, updated_us += 10 * @second, change_revision = @revision
WHERE computer_name IN (N'ws-012', N'ws-016');

DECLARE @run16 nvarchar(128) = (SELECT id FROM cipherazzi.capture_sessions WHERE computer_name = N'ws-016');
DECLARE @run11 nvarchar(128) = (SELECT id FROM cipherazzi.capture_sessions WHERE computer_name = N'ws-011');
DECLARE @first16 bigint = (SELECT first_us FROM cipherazzi.connections WHERE run_id = @run16 AND flow_id = 1);
DECLARE @first11 bigint = (SELECT first_us FROM cipherazzi.connections WHERE run_id = @run11 AND flow_id = 1) + 600 * @second;
DECLARE @event16 nvarchar(128) = LOWER(CONVERT(varchar(64), HASHBYTES('SHA2_256', 'cove-relay-fixture|event|16'), 2));
DECLARE @event11 nvarchar(128) = LOWER(CONVERT(varchar(64), HASHBYTES('SHA2_256', 'cove-relay-fixture|event|11|unmatched'), 2));

UPDATE cipherazzi.connections SET last_us += 30 * @second, change_revision = @revision,
    handshake_confirmation = N'Endpoint confirmed completion',
    crypto_json = CONCAT('{"transport":"TCP","offered_groups":"X25519MLKEM768, X25519, secp256r1","selected_group_id":4588,',
        '"handshake_confirmation":"Endpoint confirmed completion","endpoint_confirmations":[{"event_id":"', @event16,
        '","local_role":"Client","success":true,"peer_verified":1}]}')
WHERE run_id = @run16 AND flow_id = 1;

INSERT cipherazzi.endpoint_events (id, run_id, timestamp_us, provider, result, pid, peer, port, protocol, cipher, detail_json, change_revision)
VALUES
    (@event16, @run16, @first16 + 42000, N'Payroll client TLS reporter', N'Endpoint reported handshake completion', 6016,
        N'payroll.example.test', 443, N'TLS 1.3', N'TLS_AES_256_GCM_SHA384',
        CONCAT(N'{"role":"client","success":true,"peer_verified":1,"group_id":4588,"signature_scheme":2052,"matched_run_id":"', @run16, N'","matched_flow_id":1}'), @revision),
    (@event11, @run11, @first11 + 5 * @second, N'Payroll client TLS reporter', N'Endpoint reported handshake failure', 6011,
        N'198.51.100.30', 443, N'TLS 1.2', N'', N'{"role":"client","success":false,"peer_verified":-1,"group_id":-1,"signature_scheme":-1}', @revision);

DECLARE @certificates TABLE (label varchar(16), sha256 nvarchar(128));
INSERT @certificates SELECT label, LOWER(CONVERT(varchar(64), HASHBYTES('SHA2_256', CONCAT('cove-relay-fixture|certificate|', label)), 2))
FROM (VALUES ('reports'), ('issuing'), ('root'), ('device')) labels (label);
INSERT cipherazzi.certificates (sha256, metadata_json, change_revision)
SELECT sha256, CASE label
    WHEN 'reports' THEN N'{"subject":"CN=reports.example.test","issuer":"O=Example Trust, CN=Example Issuing CA 1","serial":"1000000000000002","signature_algorithm":"sha256RSA","public_key_type":"RSA","public_key_bits":2048,"not_before_us":1788220800000000,"not_after_us":1819756800000000,"dns_names":["reports.example.test","reports-alt.example.test"]}'
    WHEN 'issuing' THEN N'{"subject":"O=Example Trust, CN=Example Issuing CA 1","issuer":"O=Example Trust, CN=Example Root CA","serial":"02","signature_algorithm":"sha256RSA","public_key_type":"RSA","public_key_bits":4096,"not_before_us":1700000000000000,"not_after_us":2000000000000000,"dns_names":[]}'
    WHEN 'root' THEN N'{"subject":"O=Example Trust, CN=Example Root CA","issuer":"O=Example Trust, CN=Example Root CA","serial":"01","signature_algorithm":"sha256RSA","public_key_type":"RSA","public_key_bits":4096,"not_before_us":1600000000000000,"not_after_us":2100000000000000,"dns_names":[]}'
    ELSE N'{"subject":"CN=ws-011.example.test","issuer":"O=Example Trust, CN=Example Issuing CA 1","serial":"1000000000000003","signature_algorithm":"sha256RSA","public_key_type":"ECC","public_key_bits":256,"not_before_us":1788220800000000,"not_after_us":1819756800000000,"dns_names":[]}' END,
    @revision
FROM @certificates;

INSERT cipherazzi.connections (run_id, flow_id, first_us, last_us, source_address, source_port, destination_address, destination_port,
    tls_version, tls_name, cipher_id, cipher_name, sni, state, source_pid, source_process, source_path, group_name, key_exchange,
    encryption, key_bits, authentication, certificate_sha256, handshake_confirmation, crypto_json, change_revision)
VALUES
    (@run11, 2, @first11, @first11 + @second, N'192.0.2.11', 50002, N'198.51.100.30', 443, 771, N'TLS 1.2', 49200,
        N'TLS_ECDHE_RSA_WITH_AES_256_GCM_SHA384', N'reports.example.test', N'hellos_observed', 6111, N'reports.exe', N'', N'secp256r1', N'ECDHE',
        N'AES-256-GCM', 256, N'RSA', (SELECT sha256 FROM @certificates WHERE label = 'reports'), N'Not confirmed by endpoint',
        '{"transport":"TCP","offered_groups":"X25519, secp256r1","selected_group_id":23,"handshake_signature":"rsa_pss_rsae_sha256","handshake_confirmation":"Not confirmed by endpoint"}', @revision),
    (@run11, 3, @first11 + @second, @first11 + 9 * @second, N'192.0.2.11', 50003, N'198.51.100.40', 22, NULL, N'SSH 2.0', NULL,
        N'aes256-gcm@openssh.com', N'', N'ssh_negotiated', 6112, N'ssh.exe', N'', N'', N'curve25519-sha256', N'AES-256-GCM', 256, N'ssh-ed25519', N'',
        NULL, '{"transport":"TCP"}', @revision);

INSERT cipherazzi.connection_certificates (run_id, flow_id, role, chain_index, sha256, change_revision)
SELECT @run11, 2, link.role, link.chain_index, c.sha256, @revision
FROM (VALUES (N'server', 0, 'reports'), (N'server', 1, 'issuing'), (N'server', 2, 'root'), (N'client', 0, 'device')) link (role, chain_index, label)
JOIN @certificates c ON c.label = link.label;

COMMIT;
