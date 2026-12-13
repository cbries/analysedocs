# Security policy

Security fixes are considered for the current default branch. Please use GitHub's private
vulnerability reporting for this repository if enabled. If it is unavailable, contact a
maintainer privately; do not publish exploit details in a public issue.

Include the affected revision, configuration, impact, and sanitized reproduction steps.
Never include real documents, personal information, credentials, or private network details.
There is no guaranteed response time.

AnalyseDocs has no user authentication and listens on loopback by default. Local users and
processes that can access the application can operate it. Optional network access grants
access to the entire application without login and uses HTTP. Do not expose it directly to the
Internet or an untrusted network. See [README.de.md](README.de.md) for the network configuration,
data storage, and SMB details. Review AI-generated plans and maintain independent backups.
