# Changelog

## 1.1.0

Added optional startup retries and repeating reconnect delays for extended
network outages. Existing retry defaults are unchanged. The README shows how
to restore group subscriptions and refresh missed updates after recovery.

## 1.0.0

Initial release.

## 0.2.0

Automatic transport selection now supports IIS sites without WebSockets.
Added Server-Sent Events, Long Polling, explicit transport selection and
the ActiveTransport property. No new runtime packages.

## 0.1.0

Initial evaluation build for net48 with JSON hub calls, WebSocket transport,
optional negotiation, callback subscriptions, automatic reconnection,
loopback test fixtures and package verification.
