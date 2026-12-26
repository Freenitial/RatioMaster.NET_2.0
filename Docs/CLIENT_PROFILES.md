# Client profiles

A profile describes one build of a client: what it sends to trackers and how it answers peers. It does not cover every combination of version, platform and library.

## What a profile reproduces

**Peer ID.** Twenty raw bytes, with the client's own alphabet and escaping. In the *Peer ID* field, an ID with unprintable bytes is written `hex:` followed by 40 hexadecimal digits. µTorrent and BitTorrent IDs end with two check bytes, the start of the SHA-1 of the other eighteen. A custom ID whose prefix or check bytes do not fit the client is reported in the log.

**Key.** Generated keys of µTorrent and BitTorrent are renewed every ten minutes; the other clients keep theirs. A key you type never changes.

**Request.** Order of the parameters and headers, letter case of the escapes, accepted compressions, and the presence or absence of a `Connection` header.

| | Unescaped punctuation | Minimum interval when the tracker gives none |
|---|---|---|
| qBittorrent, Deluge | `-_.!~*()` | 30 s, and never more than one regular announce every 5 minutes |
| Transmission | `-._~` | 120 s |
| µTorrent, BitTorrent | `-._~` | none known |

**Public addresses.** libtorrent clients add `ipv4=` and `ipv6=` for private torrents, Transmission 4.1 for every torrent. Through a proxy these parameters are left out: they would reveal the address it hides.

**Peers.** Reserved bits, extension handshake, availability, DHT port, keep-alives, encryption (MSE/PE, RC4 or plaintext as the client prefers), and the metadata of public torrents. Requests for blocks are rejected.

## Where the facts come from

qBittorrent, Deluge, libtorrent and Transmission are open source: their profiles follow the code of the versions named.

- libtorrent: [`http_tracker_connection.cpp`, `bt_peer_connection.cpp`](https://github.com/arvidn/libtorrent/tree/v2.1.3/src). qBittorrent 5.3 uses libtorrent 2.1, whose announces and handshakes are those of 2.0.
- qBittorrent: [`sessionimpl.cpp`](https://github.com/qbittorrent/qBittorrent/blob/release-5.3.1/src/base/bittorrent/sessionimpl.cpp)
- Deluge: [`core.py`](https://github.com/deluge-torrent/deluge/blob/deluge-2.2.0/deluge/core/core.py)
- Transmission: [`announcer-http.cc`, `handshake.cc`, `peer-msgs.cc`](https://github.com/transmission/transmission/tree/4.1.5/libtransmission)

µTorrent and BitTorrent are closed source. Their build numbers, check bytes and ports follow published analyses, and their extension handshake the family's usual conventions.

`Tests/RequestGoldens.txt` records, byte for byte, the requests and handshakes of every built-in profile.

## Custom profiles

A file named `clients.json` in the [settings folder](../README.md#settings-and-files) is read at startup. It adds profiles or changes built-in ones. This is the format of this application, not that of the original RatioMaster.NET.

```json
{
  "format": 1,
  "default": "qBittorrent 5.3.1",
  "clients": [
    {
      "family": "qBittorrent",
      "version": "5.3.1",
      "numWant": 100
    },
    {
      "family": "Deluge",
      "version": "2.1.1 (libtorrent 1.2.15)",
      "base": "Deluge 2.2.0 (libtorrent 1.2.19)",
      "peerIdPrefixHex": "2D4445323131732D",
      "headers": [
        "Host: {host}",
        "User-Agent: Deluge/2.1.1 libtorrent/1.2.15.0",
        "Accept-Encoding: gzip",
        "Connection: close"
      ],
      "extensionClient": "Deluge/2.1.1 libtorrent/1.2.15.0",
      "supportsV2": false
    }
  ]
}
```

- The first entry changes one value of a built-in profile: same `family` and `version`, no `base`.
- The second one creates a profile from another: `base` names a built-in profile. Restate everything that names the version (`peerIdPrefixHex`, the User-Agent, `extensionClient`): a mismatch is exactly what a tracker can notice.
- Without `base`, a new profile must give all its required fields.
- `default` names any profile of the merged list.

If anything in the file is wrong, the whole file is ignored, the built-in profiles are used and a message says why.

### Fields

| Field | Accepted values |
|---|---|
| `httpProtocol` | `HTTP/1.0` or `HTTP/1.1` |
| `headers` | ASCII lines; one `Host: {host}` and one non-empty User-Agent. `Accept-Encoding` may offer `gzip`, `deflate`, `br`, `zstd` and `identity` |
| `query` | Without the leading `?`; `{infohash}`, `{peerid}`, `{port}`, `{uploaded}`, `{downloaded}`, `{left}`, `{key}` and `{event}` exactly once each |
| `peerIdPrefixHex` | 1 to 20 bytes, in hexadecimal |
| `peerIdLiteralPrefix` | ASCII prefix written unescaped in URLs |
| `peerIdTail` | `libtorrent`, `binary`, `transmission` (needs an eight-byte prefix) or `utorrent` (random bytes, then the check bytes) |
| `peerIdByteMinimum`, `peerIdByteMaximum` | Bounds of the random bytes, 0–255 |
| `urlEncoding` | `libtorrent`, `rfc3986` or `alphanumeric` |
| `unreserved` | Instead of `urlEncoding`: the punctuation left unescaped, from `-_.!~*()'` |
| `hashUpperCase`, `peerIdUpperCase` | Upper-case escapes |
| `keyLength`, `keyUpperCase` | 1 to 8 hexadecimal digits, and their case |
| `keyRefreshSeconds` | 0, or 60–86400; generated keys only |
| `numWant` | 0–200; a query with numwant must use `{numwant}` |
| `intervalFloorSeconds` | 0–3600; shortest regular interval (libtorrent: 300) |
| `defaultMinIntervalSeconds` | 0–3600; minimum interval when the tracker gives none (libtorrent 30, Transmission 120) |
| `supportsV2` | Whether pure v2 torrents can be started |
| `portRanges` | Such as `10000-64999` or `51413`; up to 16 |
| `globalAddresses` | `none`, `private` (libtorrent) or `always` (Transmission 4.1) |
| `handshakeReservedHex` | The eight reserved bytes of the handshake, 16 hexadecimal digits |
| `extensionStyle` | `none`, `libtorrent`, `transmission` or `utorrent`; must agree with the extension bit (byte 5, `0x10`) |
| `extensionClient`, `extensionRequestQueue` | `v` (64 characters at most) and `reqq` (1–10000) of the extension handshake |
| `encryptionPrefersRc4` | Choose RC4 when an encrypted peer also offers plaintext |
| `keepAliveSeconds` | 30–300; silence before a keep-alive (libtorrent 60, Transmission 100) |

Limits: UTF-8, 1 MiB, 128 profiles, 16 levels of nesting. Unknown or repeated fields are errors.
