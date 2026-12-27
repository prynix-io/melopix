# Security

Please don't report security problems in a public issue. Use **Report a vulnerability** under the **Security** tab of this repository instead.

Only the newest release gets fixes.

What is worth knowing when you look for problems: while photos are being sent, MeloPix serves them to the phone over HTTPS on the local network, with its own certificate and an address that contains a random secret. The server stops when sending ends.
