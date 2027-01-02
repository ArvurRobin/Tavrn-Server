# Tavrn-Node

Tavrn is a self-hosted, decentralized, open-source chat platform. The Tavrn Node is the program that a host runs. One
Node holds the accounts and hosts any number of Tavrn Servers, each of them a community with its own channels, messages
and voice chat. It works on its own and can optionally join a Network through a
[Network Coordinator](https://github.com/ArvurRobin/Tavrn-Network-Coordinator).

**Status:** early. A Node can be started and set up in the browser, which creates its first Node Admin. People can
create accounts, log in with a second factor, manage their account and delete it. Node Admins manage the Node in the
browser, where they can also suspend an account, reset a lost login or restore a deleted account. With a mail server,
the Node sends invitations and reset links by email. People can create Servers, join them and arrange their channels,
roles and permissions. They can chat there with replies, reactions, mentions, pinned messages, files, stickers, polls and
search, write posts with tags in forums, also from a message in another channel, and report messages to the moderators.
They can also have a profile, save, forward and schedule messages, and choose what they want to be notified about. The
Node backs itself up every night, can be restored or moved to another machine, and can update itself once there are
signed releases. For now, chatting only works with a small test client. There are no apps, voice chats or direct messages yet.

## Build

You need:

- [Git](https://git-scm.com)
- The [.NET 11 SDK](https://dotnet.microsoft.com/download/dotnet/11.0)
- For the native build, a C compiler: on Ubuntu and Debian the packages `clang` and `zlib1g-dev`, on Windows the
  workload "Desktop development with C++" of Visual Studio

Get the code together with [Tavrn-Core](https://github.com/ArvurRobin/Tavrn-Core), which lies in the folder `core`:

```shell
git clone --recurse-submodules https://github.com/ArvurRobin/Tavrn-Node.git
cd Tavrn-Node
```

Start the program while developing. It keeps its settings, database and logs in the folder you name, and stops with
Ctrl+C:

```shell
dotnet run --project src/Tavrn.Node -- --data-folder data
```

Then open http://localhost:8080 in a browser. The setup page asks for the setup code, which the Node shows in its
console, and creates the first Node Admin. You need an authenticator app for it. To start over, stop the Node and
delete the data folder.

Apps and browsers use the same port. Apps always encrypt and check the key of the Node. Browsers cannot do that yet, so
the pages with a login only open on the same machine, in the home network or in a VPN.

The port can be changed in `settings.json` in the data folder, and http://localhost:8080/health tells whether the Node
is healthy.

On the first start, the Node creates `node.key`, `backup.key` and `secrets.key` in the data folder. They belong together
with the database: if one of them is missing or belongs to another Node, the Node does not start and says why. Never
give these files to anyone.

Without `--data-folder`, the Node uses `/var/lib/tavrn-node` on Linux and `C:\ProgramData\Tavrn\tavrn-node` on
Windows.

If you lose every way to log in as Node Admin, `dotnet run --project src/Tavrn.Node -- reset-node-admin --data-folder data`
shows a link for a new login.

Run the tests:

```shell
dotnet test
```

### Test client

A small console program acts as an app until the real apps exist. With a Node running that is already set up:

```shell
dotnet run --project src/Tavrn.TestClient -- localhost:8080
```

It first shows the fingerprint of the Node's key. Compare it with the line `KeyInUse` in the log of the Node, then log
in. `help` lists what you can do. To chat, choose a channel with `go general`, write with `say Hello` and send a file
with `send picture.png`. To see how an app catches up, start a second one with its own profile, for example
`-- localhost:8080 second.json`, break the connection of the first with `drop`, and change your username in the second.
The profile file keeps you logged in, so do not give it to anyone.

### Native program

Build the native program into the folder `publish`:

```shell
dotnet publish src/Tavrn.Node --output publish
```

To run the Node as a system service, see [Installing the Tavrn Node](docs/installing.md). How a version is published is
described in [Releasing the Tavrn Node](docs/releasing.md).

This tests real updates of the native program, one that works and one that is broken:

```shell
scripts/test-update.sh linux-x64
```

If the folder `core` is empty, run `git submodule update --init`.

## Rules for the code

The build stops when code breaks a rule on formatting, naming or forbidden calls. This command repairs the formatting:

```shell
dotnet format
```

The rules come from Tavrn-Core. `.editorconfig` is a copy of `core/.editorconfig` and must stay the same.

## Licence

Tavrn is free software under the [AGPL-3.0](LICENSE). Whoever offers a modified version to others, also as a hosted
service, must publish their changes.

An [extra permission for the App Store](LICENSE-EXCEPTION.md) is planned. It is still a draft, and contributions from
others can only be accepted once it is final.

## Security

Please report security holes [privately](SECURITY.md).
