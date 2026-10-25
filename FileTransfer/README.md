# FileTransfer

A small Windows Forms app (.NET 8) for sending a file directly from one computer to another on the same network.

## Usage

1. On the receiving computer, start the app and click **Receive**. It shows its name and IP address and waits on TCP port 50505.
2. On the sending computer, start the app, click **Send...**, pick a file and enter the receiver's name or IP address.
3. The receiver is asked whether to accept the file and where to save it.
4. The file is streamed across and its SHA-256 checksum is verified before it is saved.

Note: Windows Firewall will ask to allow the app the first time you click **Receive**. Allow it on private networks, or open TCP port 50505 inbound.

## Handshake

| Step | Sender | Receiver |
|---|---|---|
| 1 | `Hello` (magic, protocol version, machine name) | |
| 2 | | `HelloAck` (machine name), or `Reject` if the version doesn't match |
| 3 | `Offer` (file name, size, SHA-256) | |
| 4 | | `Accept`, or `Reject` if the user declines |
| 5 | file bytes | written to `<name>.part` while hashing |
| 6 | | `Complete` if the checksum matches, otherwise `Failed`; the part file is removed |

## Build

```powershell
dotnet run --project FileTransfer
dotnet publish FileTransfer -c Release -r win-x64 --self-contained false
```

Traffic is not encrypted, so use it on networks you trust.
