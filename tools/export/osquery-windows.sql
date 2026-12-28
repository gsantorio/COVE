-- What a Windows machine runs, and the certificates in the stores of the machine, not of its users. Reads only; nothing is changed or sent.
--   Get-Content -Raw .\osquery-windows.sql | & "$env:ProgramFiles\osquery\osqueryi.exe" --json | Out-File -Encoding utf8 server01.json
SELECT i.hostname,
  (SELECT group_concat(address, ' ') FROM interface_addresses WHERE address NOT LIKE '127.%' AND address <> '::1' AND address NOT LIKE 'fe80%') AS addresses,
  (SELECT unix_time FROM time) AS unix_time, p.source_table, p.name, p.version
FROM system_info i CROSS JOIN (
  SELECT 'os_version' AS source_table, name, version FROM os_version
  UNION ALL SELECT 'programs', name, version FROM programs
) p;
SELECT i.hostname, (SELECT unix_time FROM time) AS unix_time, 'certificates' AS source_table,
  c.common_name, c.issuer2, c.serial, c.sha1, c.ca, c.not_valid_before, c.not_valid_after, c.key_algorithm, c.key_strength, c.signing_algorithm
FROM system_info i CROSS JOIN certificates c WHERE c.ca = 0 AND c.store_location = 'LocalMachine';
