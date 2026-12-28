-- What a Linux machine runs, and the certificates osquery finds on it. Reads only; nothing is changed or sent.
--   osqueryi --json < osquery-linux.sql > server01.json
-- Every row carries the machine's name, its addresses and the time, so files of several machines can be joined with cat.
SELECT i.hostname,
  (SELECT group_concat(address, ' ') FROM interface_addresses WHERE interface NOT LIKE 'docker%' AND address NOT LIKE '127.%' AND address <> '::1' AND address NOT LIKE 'fe80%') AS addresses,
  (SELECT unix_time FROM time) AS unix_time, p.source_table, p.name, p.version
FROM system_info i CROSS JOIN (
  SELECT 'os_version' AS source_table, name, version FROM os_version
  UNION ALL SELECT 'deb_packages', name, version FROM deb_packages
    WHERE status LIKE '% installed' AND (name IN ('openssl', 'openssh-server', 'nginx', 'apache2', 'haproxy', 'nodejs') OR name LIKE 'libssl%' OR name LIKE 'openjdk-%' OR name LIKE 'temurin-%')
  UNION ALL SELECT 'rpm_packages', name, version FROM rpm_packages
    WHERE name IN ('openssl', 'openssl-libs', 'openssh-server', 'nginx', 'httpd', 'haproxy', 'nodejs') OR name LIKE 'java-%' OR name LIKE 'temurin-%'
) p;
SELECT i.hostname, (SELECT unix_time FROM time) AS unix_time, 'certificates' AS source_table,
  c.common_name, c.issuer2, c.serial, c.sha1, c.ca, c.not_valid_before, c.not_valid_after, c.key_algorithm, c.key_strength, c.signing_algorithm
FROM system_info i CROSS JOIN certificates c WHERE c.ca = 0;
