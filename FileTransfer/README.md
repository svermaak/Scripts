# FileTransfer

A small Windows Forms app (.NET 8) that sends a file from one computer to another **by sound**: the sender's speaker talks to the receiver's microphone, and the receiver answers back the same way.

## Usage

1. Place the two computers close together (speakers facing the other's microphone) and set the volume to around 50–70%.
2. On the receiving computer, start the app and click **Receive**. It listens on the microphone.
3. On the sending computer, start the app, click **Send...** and pick a file (up to 64 KB).
4. The two apps do a handshake by sound, then the receiver is asked whether to accept the file and where to save it.
5. The file is sent in 32-byte frames. Each frame is acknowledged, and any frame that is misheard is sent again.
6. The receiver checks the whole file's CRC-32 before saving it.

Note: sound is slow. Expect roughly 8 bytes a second, so a 1 KB file takes about 2 minutes. It is meant for small text files, keys and notes, not photos.

Note: turn off microphone "audio enhancements", noise suppression and echo cancellation (Sound settings → Recording device → Properties). They treat steady tones as noise and filter them out.

## How the sound works

| Part | Detail |
|---|---|
| Modulation | 16-tone FSK, 1800–3300 Hz in 100 Hz steps; each 30 ms tone carries 4 bits |
| Preamble | 240 ms of 1200 Hz, then one 30 ms symbol of 1500 Hz; the switch from one to the other marks where data starts |
| Detection | Goertzel filter over the last 20 ms of each symbol (the first 10 ms is skipped to let room echo die down) |
| Frame | length, type, sequence number, up to 32 bytes of data, CRC-16 |
| Half duplex | each side stops listening while it plays, so it doesn't hear itself |

## Handshake

| Step | Sender | Receiver |
|---|---|---|
| 1 | `Hello` (protocol version, computer name) | |
| 2 | | `HelloAck` (computer name), or `Reject` if the version doesn't match |
| 3 | `Offer` (size, CRC-32, file name) | |
| 4 | | `Accept`, or `Reject` if the user declines |
| 5 | `Data` (sequence number, 32 bytes), repeated | `Ack` (sequence number) for each |
| 6 | `End` | `Done` if the CRC-32 matches, otherwise `Failed` |

Every frame is resent if its answer isn't heard within a few seconds.

## Build

```powershell
dotnet run --project FileTransfer
dotnet publish FileTransfer -c Release -r win-x64 --self-contained false
```

Anyone within earshot can record the transfer, so don't send secrets unencrypted.
