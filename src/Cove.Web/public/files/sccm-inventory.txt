-- Configuration Manager inventory in COVE's CSV layout. It only reads.
-- STATUS: UNTESTED against a real site database. The views and their ResourceID join are documented by Microsoft; the
-- columns ProductName0, ProductVersion0, Publisher0 and InstallDate0 are not described there. Check them on your site:
--   SELECT TOP 1 * FROM v_GS_INSTALLED_SOFTWARE
-- One row per device and product. A device without data still gives a row, so COVE can report the gap.
SET NOCOUNT ON;

-- The time zone your site stores LastHWScan in, for example '+00:00' or '-05:00'. COVE refuses a time without a zone.
DECLARE @Zone varchar(6) = NULL;
IF @Zone IS NULL THROW 50000, 'Set @Zone at the top of this file first.', 1;

SELECT 'v_GS_OPERATING_SYSTEM' AS inventoryClass,
       SYS.ResourceID AS resourceId,
       SYS.Netbios_Name0 AS deviceName,
       '' AS siteCode,
       OS.GroupID AS groupId,
       OS.Caption0 AS productName,
       OS.Version0 AS release,
       '' AS publisher,
       '' AS provider,
       '' AS edition,
       '' AS architecture,
       '' AS installDate,
       CONVERT(varchar(23), WS.LastHWScan, 126) + @Zone AS lastInventoryAt
FROM v_R_System SYS
LEFT JOIN v_GS_OPERATING_SYSTEM OS ON OS.ResourceID = SYS.ResourceID
LEFT JOIN v_GS_WORKSTATION_STATUS WS ON WS.ResourceID = SYS.ResourceID
WHERE SYS.Client_Type0 = 1
UNION ALL
SELECT 'v_GS_INSTALLED_SOFTWARE',
       SYS.ResourceID,
       SYS.Netbios_Name0,
       '',
       SW.GroupID,
       SW.ProductName0,
       SW.ProductVersion0,
       SW.Publisher0,
       '',
       '',
       '',
       CONVERT(varchar(8), SW.InstallDate0, 112),
       CONVERT(varchar(23), WS.LastHWScan, 126) + @Zone
FROM v_R_System SYS
LEFT JOIN v_GS_INSTALLED_SOFTWARE SW ON SW.ResourceID = SYS.ResourceID
LEFT JOIN v_GS_WORKSTATION_STATUS WS ON WS.ResourceID = SYS.ResourceID
WHERE SYS.Client_Type0 = 1
ORDER BY resourceId, inventoryClass, groupId;
