# AWS CloudTrail logs (`aws.cloudtrail`)

Reads the `tlsDetails` of AWS CloudTrail log files: which address and which program called which AWS service, and how that connection agreed its key. A person exports the files and uploads them. Nothing connects to AWS.

**Verification: sample files only.** The fixtures follow AWS's published examples. No log of a real account has been read.

## What AWS documents

| Fact | Source, read 2026-12-27 |
|---|---|
| A log file is a JSON object with a `Records` list, delivered as `.json.gz` | [Log file examples](https://docs.aws.amazon.com/awscloudtrail/latest/userguide/cloudtrail-log-file-examples.html) |
| `tlsDetails` holds `tlsVersion`, `cipherSuite`, `clientProvidedHostHeader` and `keyExchange`. It is optional, and absent when an AWS service made the call for you | [Record contents](https://docs.aws.amazon.com/awscloudtrail/latest/userguide/cloudtrail-event-reference-record-contents.html) |
| AWS KMS writes `keyExchange` since November 26, 2025 | [Document history of AWS KMS](https://docs.aws.amazon.com/kms/latest/developerguide/dochistory.html), [example entry](https://docs.aws.amazon.com/kms/latest/developerguide/ct-decrypt.html) |
| Amazon S3 writes it, with `X25519MLKEM768`, `SecP256r1MLKEM768`, `x25519`, `secp256r1` or `secp384r1` | [S3 user guide](https://docs.aws.amazon.com/AmazonS3/latest/userguide/UsingEncryptionInTransit.PQ-TLS.html) |
| AWS Payment Cryptography writes it, and more services follow over time | [AWS's plan for the move](https://aws.amazon.com/security/post-quantum-cryptography/migrating-to-post-quantum-cryptography/) |
| The host name of an S3 access point holds the account number | [Naming access points](https://docs.aws.amazon.com/AmazonS3/latest/userguide/access-points-naming.html) |

## What is read

| Field | Goes to |
|---|---|
| `eventTime` (required) | Observation time |
| `sourceIPAddress` | Client address. The name of an AWS service, or "AWS Internal", is dropped and the client is unknown |
| `userAgent` | The first program with its version, such as `aws-cli/2.40.1`. The rest is dropped, and so is a first program that looks like an identifier |
| `tlsDetails.clientProvidedHostHeader` | Server name and port. When it holds an account number, only the part after it is kept |
| `eventSource` | Server name when there is no usable host name |
| `tlsDetails.tlsVersion`, `cipherSuite`, `keyExchange` | Protocol version, cipher suite, selected group |

**Never read:** `userIdentity` (user, role, account, access key), request parameters, response elements, resources, request and event numbers, and every other field. `ClientsBehindTests` imports a file with planted values and looks for them in every table and stored file.

A bucket name in the server name stays, because it is part of the address the client connected to.

## What the evidence means

- **State: observed.** The AWS service is one end of the connection and says what that connection used. It is not a declaration or a test. The method is `endpointReport` and the handshake counts as confirmed at the server's end, because the service answered a call over it.
- **`observedRole` is `unknown`**, and `Computer` is the log, `cloudtrail:{source code}`. The client is known by its address, which inventory names when exactly one machine has it. Behind NAT the address is the gateway's.
- **The program is what the client says of itself.** A client can write anything there.
- **No `keyExchange` is not a finding.** Under TLS 1.3 the result stays unknown. Up to TLS 1.2 the cipher suite proves that the key exchange was classical.
- **Calls, not connections.** One connection can carry many calls. Calls with the same client, program, service and TLS details within one clock hour of UTC are kept once per connection code. The first one in the file gives the time. The rest count as duplicates, and so does a call from that hour in a later file with another first time: it is stored as a newer revision of the same entry.
- **One connection can be counted twice** when a computer's own sensor reports it too. The two are not joined, because the log names no port of the client.
- **AWS is added as an outside service** named `amazonaws.com`, unless inventory describes the address. Nobody describes AWS's own addresses in inventory.

## Limits

The upload limit (64 MiB by default) and 100,000 entries a file. A compressed file, a file without `Records` and a file that is cut off are refused. An entry without `tlsDetails` is rejected and the import counts it.

## How to get this file

    aws s3 cp --recursive s3://BUCKET/AWSLogs/ACCOUNT/CloudTrail/REGION/2026/12/01/ ./cloudtrail/

    # One file, with only the fields that are read
    zcat cloudtrail/*.json.gz | jq -c '.Records[] | select(.tlsDetails) | {eventTime, eventSource, sourceIPAddress, userAgent, tlsDetails}' | jq -cs '{Records: .}' > cloudtrail.json

Upload `cloudtrail.json` on the connection's panel, or send it [by script](sending-files-by-script.md).
