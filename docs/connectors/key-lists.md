# Key lists of AWS KMS, Azure Key Vault and Google Cloud KMS (`cloud.key-list`)

Reads what the command lines of three key services print about keys, and keeps what each key is. Never the key.

**Verification: fixture only.** Tested with synthetic lists in the shapes of the vendors' pages (`fixtures/key-lists`). No list of a real account has been read, and the commands below have not been run against one.

## Export the list

AWS, once for each region and account:

    { aws kms list-keys --region REGION --output json
      for id in $(aws kms list-keys --region REGION --query 'Keys[].KeyId' --output text); do
        aws kms describe-key --region REGION --key-id "$id" --output json
        aws kms get-key-rotation-status --region REGION --key-id "$id" --output json 2>/dev/null
      done
      aws kms list-aliases --region REGION --output json
    } > aws-keys-REGION.json

`get-key-rotation-status` fails for keys that AWS cannot rotate by itself. That is expected, and their rotation stays not known.

Azure, once for each vault. The list alone does not name the type of a key, so each key is shown too:

    { az keyvault key list --vault-name VAULT --output json
      for name in $(az keyvault key list --vault-name VAULT --query "[].name" -o tsv); do
        az keyvault key show --vault-name VAULT --name "$name" --output json
      done
    } > VAULT-keys.json

Azure leaves the keys of certificates out of that list. Add `--include-managed true` to both list commands to have them too.

Google, once for each location and project:

    for ring in $(gcloud kms keyrings list --location=LOCATION --format='value(name)'); do
      gcloud kms keys list --keyring="$ring" --location=LOCATION --format=json
    done > google-keys-LOCATION.json

The connection on the Connections page has the same commands for PowerShell. A file may hold any number of these answers one after the other, in any order, also of several services. UTF-16 text with a byte order mark is accepted.

## What is kept

| Kept | AWS | Azure | Google |
|---|---|---|---|
| ID | `Arn`, `KeyArn` or `KeyId` | `kid` without the version | `name` |
| Name | `AliasName`, else `KeyId` | last part of `kid` | last part of `name` |
| Type, size, curve | `KeySpec` or `CustomerMasterKeySpec` | `kty` with `crv` or `keySize`. For RSA without `keySize`, the length of `n` | `primary.algorithm`, else `versionTemplate.algorithm` |
| Purpose | `KeyUsage` | `key_ops` or `keyOps` | `purpose` |
| State | `KeyState` | `enabled` | `primary.state` |
| Created | `CreationDate` | `created` | `createTime` |
| Rotation | `KeyRotationEnabled`, `RotationPeriodInDays`, `NextRotationDate` | not in the list: not known | `rotationPeriod`, `nextRotationTime` |
| Protection | `Origin` | `hsmPlatform` | `protectionLevel` |
| In an HSM | yes for `AWS_CLOUDHSM`, else not known | `kty` ends in `-HSM` | `protectionLevel` |
| System | none | tag `cove-system` | label `cove-system` |

Everything else is dropped, such as `AWSAccountId`, `Description`, every other tag or label, attestations, and the public key values `n`, `e`, `x` and `y`. An ARN holds the number of the account, and it stays part of the ID.

A key is `configured` evidence. A list shows that the key exists and what it is, not that anything uses it. The lists do not say when they were made, so the order of upload decides which of two is newer. Leaving a key out of a later list never deletes it.

## Which system a key belongs to

A key belongs to a system only where somebody says so:

- Azure tag or Google label `cove-system` with the name of the system as the inventory has it. Upper and lower case do not matter. Google allows only lowercase letters, digits, dashes, underscores and international characters.
- `keyReference` in the owner template [storageProtection](owner-templates.md), with exactly the ID of the key, or its name when only one key has that name.

Any other key is listed for the site as "Not placed".

## How a key is judged

Only a type that is on the vendor's own page gets a verdict. Any other name is "Not known", also when it looks post-quantum.

| Verdict | AWS | Azure | Google |
|---|---|---|---|
| Not quantum-safe | `RSA_*`, `ECC_*`, `SM2` | `RSA`, `EC` | `RSA_*`, `EC_SIGN_*`, `KEM_ECDH_*` |
| Quantum-safe | `ML_DSA_44`, `_65`, `_87`, `ML_KEM_512`, `_768`, `_1024` | none | `ML_KEM_768`, `ML_KEM_1024`, `KEM_XWING`, `PQ_SIGN_ML_DSA_*`, `PQ_SIGN_SLH_DSA_SHA2_128S`, `PQ_SIGN_HASH_SLH_DSA_SHA2_128S_SHA256` |
| Not at risk (symmetric) | `SYMMETRIC_DEFAULT`, `HMAC_*` | `oct` | `GOOGLE_SYMMETRIC_ENCRYPTION`, `AES_*`, `HMAC_*` |
| Not known | any other | no type in the list, or any other | `EXTERNAL_SYMMETRIC_ENCRYPTION`, any other |

Azure documents no post-quantum key type. In the China Regions of AWS, `SYMMETRIC_DEFAULT` is SM4 and is judged as that.

## Keys are refused

The whole file is refused with `prohibited_content`, and no row of it is kept, when it holds:

- a private or secret member of a JSON Web Key with a value: `d`, `dp`, `dq`, `p`, `q`, `qi`, `oth`, `k`, `t`, `key_hsm`
- a field such as `Plaintext`, `CiphertextBlob`, `PrivateKeyPlaintext`, `KeyMaterial`, `ImportToken`, `SharedSecret` or `wrappedKey`, which other commands of these services print
- a PEM private key

The search is a safeguard and not proof that a file is clean. If a key was uploaded by mistake, treat it as exposed and replace it.

## Limits

One file up to 16 MiB. An ID may have 300 characters.

## Sources

Read on 2026-12-27.

| What | Where |
|---|---|
| AWS commands and their output | https://docs.aws.amazon.com/cli/latest/reference/kms/list-keys.html, `describe-key.html`, `get-key-rotation-status.html` and `list-aliases.html` beside it |
| AWS key specs | https://docs.aws.amazon.com/kms/latest/developerguide/symm-asymm-choose-key-spec.html |
| AWS time formats | https://docs.aws.amazon.com/cli/latest/userguide/cli-configure-files.html |
| Azure commands | https://learn.microsoft.com/en-us/cli/azure/keyvault/key |
| Azure output fields | https://learn.microsoft.com/en-us/rest/api/keyvault/keys/get-key/get-key and `get-keys/get-keys`; for the shape the command line gives them, `_transformers.py` of the `keyvault` module in https://github.com/Azure/azure-cli |
| Azure key types | https://learn.microsoft.com/en-us/azure/key-vault/keys/about-keys |
| Google commands | https://cloud.google.com/sdk/gcloud/reference/kms/keys/list and `kms/keyrings/list` |
| Google fields and algorithms | https://cloud.google.com/kms/docs/reference/rest/v1/projects.locations.keyRings.cryptoKeys, https://cloud.google.com/kms/docs/reference/rest/v1/CryptoKeyVersionAlgorithm and https://cloud.google.com/kms/docs/algorithms |
| Google labels | https://cloud.google.com/kms/docs/labeling-keys |
