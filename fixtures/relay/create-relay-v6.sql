-- COVE synthetic fixture: tables shaped like a Cipherazzi Relay database, schema version 6.
-- Written by COVE. Only table, column and type names follow upstream. See README.md for the departures.
-- Run in an empty database. No batch separators are needed.
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
SET NOCOUNT ON;

ALTER DATABASE CURRENT SET ALLOW_SNAPSHOT_ISOLATION ON;
EXEC('CREATE SCHEMA cipherazzi');

CREATE TABLE cipherazzi.metadata (
    id bigint NOT NULL PRIMARY KEY CHECK (id = 1),
    schema_version bigint NOT NULL,
    revision bigint NOT NULL,
    observation_revision bigint NOT NULL DEFAULT 0,
    database_id uniqueidentifier NOT NULL
);

CREATE TABLE cipherazzi.replication_sources (
    source_id nvarchar(128) NOT NULL PRIMARY KEY,
    revision bigint NOT NULL
);

CREATE TABLE cipherazzi.capture_sessions (
    id nvarchar(128) NOT NULL PRIMARY KEY,
    computer_name nvarchar(max) NOT NULL,
    source nvarchar(max) NOT NULL DEFAULT N'Packet Monitor',
    process_status nvarchar(max) NOT NULL DEFAULT N'Process events active',
    status nvarchar(max) NOT NULL DEFAULT N'running',
    started_us bigint NOT NULL,
    updated_us bigint NOT NULL,
    stopped_us bigint NULL,
    packets bigint NOT NULL DEFAULT 0,
    bytes bigint NOT NULL DEFAULT 0,
    capture_lost bigint NOT NULL DEFAULT 0,
    queue_lost bigint NOT NULL DEFAULT 0,
    storage_lost bigint NOT NULL DEFAULT 0,
    process_events_lost bigint NOT NULL DEFAULT 0,
    telemetry_lost bigint NOT NULL DEFAULT 0,
    truncated bigint NOT NULL DEFAULT 0,
    malformed bigint NOT NULL DEFAULT 0,
    fragments bigint NOT NULL DEFAULT 0,
    unsupported bigint NOT NULL DEFAULT 0,
    flow_limit bigint NOT NULL DEFAULT 0,
    reassembly_limit bigint NOT NULL DEFAULT 0,
    observations bigint NOT NULL DEFAULT 0,
    active_flows bigint NOT NULL DEFAULT 0,
    buffered_bytes bigint NOT NULL DEFAULT 0,
    change_revision bigint NOT NULL
);

CREATE TABLE cipherazzi.certificates (
    sha256 nvarchar(128) NOT NULL PRIMARY KEY,
    metadata_json nvarchar(max) NOT NULL,
    der varbinary(max) NOT NULL DEFAULT 0x,
    change_revision bigint NOT NULL
);

CREATE TABLE cipherazzi.connections (
    id bigint IDENTITY(1,1) NOT NULL PRIMARY KEY,
    run_id nvarchar(128) NOT NULL REFERENCES cipherazzi.capture_sessions (id),
    flow_id bigint NOT NULL,
    first_us bigint NOT NULL,
    last_us bigint NOT NULL,
    source_address nvarchar(max) NOT NULL,
    source_port bigint NOT NULL,
    destination_address nvarchar(max) NOT NULL,
    destination_port bigint NOT NULL,
    ip_version bigint NOT NULL DEFAULT 4,
    transport nvarchar(max) NULL DEFAULT N'TCP',
    tls_version bigint NULL,
    tls_name nvarchar(max) NULL,
    cipher_id bigint NULL,
    cipher_name nvarchar(max) NULL,
    sni nvarchar(253) NOT NULL DEFAULT N'',
    offered_versions nvarchar(max) NOT NULL DEFAULT N'',
    offered_ciphers nvarchar(max) NOT NULL DEFAULT N'',
    offered_alpn nvarchar(max) NOT NULL DEFAULT N'',
    selected_alpn nvarchar(max) NOT NULL DEFAULT N'',
    state nvarchar(max) NOT NULL DEFAULT N'hellos_observed',
    detail nvarchar(max) NOT NULL DEFAULT N'',
    ech_offered bigint NOT NULL DEFAULT 0,
    retry_seen bigint NOT NULL DEFAULT 0,
    source_pid bigint NULL,
    source_process nvarchar(max) NOT NULL DEFAULT N'',
    source_path nvarchar(max) NOT NULL DEFAULT N'',
    source_process_started_us bigint NULL,
    source_evidence nvarchar(max) NOT NULL DEFAULT N'',
    source_account nvarchar(max) NOT NULL DEFAULT N'',
    source_account_domain nvarchar(max) NOT NULL DEFAULT N'',
    source_account_sid nvarchar(max) NOT NULL DEFAULT N'',
    source_service_name nvarchar(max) NOT NULL DEFAULT N'',
    destination_pid bigint NULL,
    destination_process nvarchar(max) NOT NULL DEFAULT N'',
    destination_path nvarchar(max) NOT NULL DEFAULT N'',
    destination_process_started_us bigint NULL,
    destination_evidence nvarchar(max) NOT NULL DEFAULT N'',
    destination_account nvarchar(max) NOT NULL DEFAULT N'',
    destination_account_domain nvarchar(max) NOT NULL DEFAULT N'',
    destination_account_sid nvarchar(max) NOT NULL DEFAULT N'',
    destination_service_name nvarchar(max) NOT NULL DEFAULT N'',
    crypto_json varchar(max) COLLATE Latin1_General_100_BIN2_UTF8 NOT NULL DEFAULT '{}',
    crypto_profile nvarchar(max) NULL,
    policy_fields bigint NOT NULL DEFAULT 0,
    group_name nvarchar(max) NOT NULL DEFAULT N'',
    group_class nvarchar(max) NULL,
    key_exchange nvarchar(max) NOT NULL DEFAULT N'',
    encryption nvarchar(max) NOT NULL DEFAULT N'',
    key_bits bigint NULL,
    hash_name nvarchar(max) NOT NULL DEFAULT N'',
    authentication nvarchar(max) NOT NULL DEFAULT N'',
    psk_mode nvarchar(max) NOT NULL DEFAULT N'',
    handshake_confirmation nvarchar(max) NULL,
    certificate_sha256 nvarchar(max) NOT NULL DEFAULT N'',
    http_host nvarchar(max) NULL,
    http_hosts bigint NOT NULL DEFAULT 0,
    hello_latency_us bigint NULL,
    alert nvarchar(max) NOT NULL DEFAULT N'',
    ended_us bigint NULL,
    close_reason nvarchar(max) NOT NULL DEFAULT N'',
    change_revision bigint NOT NULL,
    CONSTRAINT connections_flow UNIQUE (run_id, flow_id)
);
CREATE INDEX connections_changes ON cipherazzi.connections (change_revision);

CREATE TABLE cipherazzi.endpoint_events (
    id nvarchar(128) NOT NULL PRIMARY KEY,
    run_id nvarchar(128) NOT NULL REFERENCES cipherazzi.capture_sessions (id),
    timestamp_us bigint NOT NULL,
    provider nvarchar(max) NOT NULL,
    kind nvarchar(max) NOT NULL DEFAULT N'TLS endpoint',
    result nvarchar(max) NOT NULL,
    pid bigint NOT NULL DEFAULT 0,
    peer nvarchar(max) NOT NULL DEFAULT N'',
    port bigint NOT NULL DEFAULT 0,
    protocol nvarchar(max) NOT NULL DEFAULT N'',
    cipher nvarchar(max) NOT NULL DEFAULT N'',
    certificate_id nvarchar(max) NOT NULL DEFAULT N'',
    detail_json nvarchar(max) NOT NULL DEFAULT N'{}',
    change_revision bigint NOT NULL
);

CREATE TABLE cipherazzi.connection_certificates (
    run_id nvarchar(128) NOT NULL,
    flow_id bigint NOT NULL,
    role nvarchar(16) NOT NULL,
    chain_index bigint NOT NULL,
    sha256 nvarchar(128) NOT NULL REFERENCES cipherazzi.certificates (sha256),
    change_revision bigint NOT NULL,
    PRIMARY KEY (run_id, flow_id, role, chain_index),
    FOREIGN KEY (run_id, flow_id) REFERENCES cipherazzi.connections (run_id, flow_id)
);
CREATE INDEX connection_certificates_lookup ON cipherazzi.connection_certificates (change_revision);

-- Upstream gives this table no change_revision. The links change together with their endpoint report.
CREATE TABLE cipherazzi.endpoint_certificates (
    event_id nvarchar(128) NOT NULL REFERENCES cipherazzi.endpoint_events (id),
    sha256 nvarchar(128) NOT NULL REFERENCES cipherazzi.certificates (sha256),
    PRIMARY KEY (event_id, sha256)
);
