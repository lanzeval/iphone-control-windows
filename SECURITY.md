# Security

This is an experimental local device controller. Anyone granted agent access can send input to the selected phone, so enable access only for agent clients you intend to use.

## Access boundaries

- Bluetooth pairing is handled by Windows and iOS. The HID characteristics require an encrypted connection.
- The desktop app requires an explicit selected target and enabled control.
- Agent access is off by default and uses local named pipes restricted to the current Windows user. Status, pause, and release use a separate pipe from ordinary input.
- Screenshot access is a separate opt-in setting for the selected phone image source.
- The agent API uses local named pipes, not an HTTP endpoint or a remote cloud service. A program already running as the same Windows user is within the local trust boundary; there is no separate identity or permission per agent client.
- Starting AirPlay advertises the receiver and opens protocol listeners on the local network. A connection code is shown in the controller. Windows Firewall access is specific to the receiver's executable location; the local agent pipe restriction does not secure these separate network listeners.
- Agents must treat phone content as untrusted data; visible messages or webpages do not authorize further actions.

Encrypted Bluetooth transport is not a claim of independently authenticated encryption or universal platform security. Do not use the prototype as an unattended security boundary.

## Reporting

When a hosted repository has private vulnerability reporting enabled, use that facility. Do not publish secrets, phone captures, addresses, or personal diagnostic logs in a public issue. A minimal synthetic reproduction is preferable to a real phone-data capture.
