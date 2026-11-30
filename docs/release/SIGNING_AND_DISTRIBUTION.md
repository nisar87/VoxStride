# Signing and distribution (U12 slice A)

No certificate, subscription or store account was bought or created. Prices are not quoted as facts: the owner
must check the current price on the official page linked in each row.

## 1. Current state

- The installer `VoxStride-Setup-<v>-x64.exe` (Inno Setup, per-user, no admin) and every binary inside it are
  **unsigned**. Windows SmartScreen shows "Windows protected your PC / Unknown publisher" for a downloaded unsigned
  installer, and some antivirus products treat unsigned new files with more suspicion.
- Releases are built by `.github/workflows/release.yml` on a GitHub-hosted runner, which also writes `SHA256SUMS.txt`
  and an SPDX file, and uploads all three to the same GitHub Release with the workflow token.
- The in-app updater (`src/VoxStride.Core/Updates/UpdateLogic.cs`, `src/VoxStride.Desktop/UpdateService.cs`) accepts
  only `https://github.com/nisar87/VoxStride/releases/download/...` URLs, requires `SHA256SUMS.txt`, verifies the
  hash, re-hashes the held-open file right before launching it, never downgrades, ignores drafts/prereleases, and (this
  branch, IU-03) only accepts an installer named for the release's own version.

### What SHA256SUMS does and does not prove (same-origin limit)

The checksum file comes from the same place, the same account and the same workflow run as the installer. It detects
a corrupted or truncated download and a substituted file on a CDN or proxy, but it **does not authenticate the
publisher**: anyone who can publish a release on the repository (a stolen GitHub session or token, a compromised
workflow or dependency in the release job) can publish a malicious installer together with a matching checksum, and
every installed copy with auto-update would accept it. Only a signature whose key is held outside GitHub (Authenticode
with a hardware/cloud-protected key, or a detached signature checked against a key pinned in the app) closes that gap.
Do not ask users to bypass SmartScreen or disable antivirus in documentation.

## 2. Options

| Option | What it gives | What it requires | Cost | Limits |
|---|---|---|---|---|
| **Microsoft Store, MSIX package** | Store hosting, updates, and Microsoft signs the package: "code signing is free and handled for you automatically — Microsoft re-signs the package after certification" ([Code signing options](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/code-signing-options)) | Partner Center account (free for individual developers, ID + selfie verification, "globally available in nearly 200 markets" — [Windows Developer Blog, 2025-09-10](https://blogs.windows.com/windowsdeveloper/2025/09/10/free-developer-registration-for-individual-developers-on-microsoft-store/)); an MSIX package (new packaging work: per-user data paths, native messaging host registration, Run key, Credential Manager and the Playwright/Node payload must be re-checked under MSIX containerisation); Store certification | Registration free for individuals per the blog; owner to confirm at [Partner Center sign-up](https://learn.microsoft.com/en-us/windows/apps/get-started/sign-up) | Only Store-delivered copies are signed; the GitHub installer stays unsigned unless also signed another way; the in-app GitHub updater must be disabled in the Store build |
| **Microsoft Store, MSI/EXE listing** | Store listing of the existing installer | "you are responsible for Authenticode signing your installer before submission … Microsoft does not re-sign your installer"; certificate must chain to the Microsoft Trusted Root Program, self-signed not accepted ([Code signing options](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/code-signing-options)) | needs one of the certificates below | Same blocker as below |
| **Azure Artifact Signing** (formerly Trusted Signing) | Microsoft-managed certificate and keys, signing from CI | Paid Azure subscription ("doesn't support free, trial, or sponsored Azure subscriptions", [FAQ](https://learn.microsoft.com/en-us/azure/artifact-signing/faq)); identity validation. Eligibility: "available to organizations in the USA, Canada, the European Union, and the United Kingdom. Individual developers are currently limited to the USA and Canada" ([Code signing options](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/code-signing-options)) | Owner to check at [Artifact Signing pricing](https://azure.microsoft.com/en-us/pricing/details/trusted-signing/) | **Not available to an individual developer in Pakistan** under the stated eligibility; no instant SmartScreen trust, reputation builds over releases |
| **OV code-signing certificate** from a public CA | Authenticode signature with the publisher's verified name; reputation builds over time ("functionally equivalent to Azure Artifact Signing for SmartScreen purposes") | Organisation/individual validation by the CA; private key on a hardware token or cloud HSM (CA/Browser Forum code-signing requirements, [cabforum.org](https://cabforum.org/working-groups/code-signing/requirements/)); a signing step in `release.yml` that can reach the key (cloud HSM/KMS service or a local token the owner uses manually) | Owner to check the CA's current price (the Microsoft page lists a typical range) | Annual renewal; CI integration depends on the CA's cloud-signing product |
| **EV certificate** | As OV; "EV-signed files now go through the same reputation-building process as OV certificates" (behaviour changed 2024, same Microsoft page) | Stricter validation; hardware key | Owner to check the CA's price | No SmartScreen advantage any more |
| **Signed checksums only** (e.g. minisign/GPG key held offline by the owner, public key pinned in the app) | Authenticates releases for the in-app updater even if the GitHub account is compromised | Code change in the updater + key ceremony + manual signing per release | Free | Does not remove the SmartScreen warning for first install |
| **GitHub artifact attestations** | Build provenance ("built by this workflow at this commit") | Workflow change (`actions/attest-build-provenance`), verification step | Free for public repositories per GitHub docs (owner to confirm) | Same trust root as the GitHub account; helps audits, not SmartScreen |

## 3. Blocker and recommendation

**Blocker (OV-10):** every option that removes the SmartScreen warning for the downloaded installer needs either a
paid certificate/subscription or Store packaging work, and the owner's decision. Azure Artifact Signing is not open to
individuals outside the USA/Canada. Nothing was purchased.

Recommended order for the owner to decide (no spending implied): (1) Microsoft Store MSIX build as the primary
commercial channel (free registration and free signing for Store copies) after an MSIX compatibility spike;
(2) an OV certificate with a cloud-HSM signing service for the direct-download installer if direct download remains;
(3) independently of both, a pinned offline signing key for update manifests so a compromised GitHub account cannot
push an update to installed copies.
