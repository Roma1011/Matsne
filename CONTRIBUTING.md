# Contributing to Matsne

Reports, ideas and code are all welcome.

## Report a problem

Open an [issue](https://github.com/Roma1011/Matsne/issues) and write:

- what you did, what you expected, and what happened instead;
- your version of Matsne (it is in **Settings**) and of Windows;
- whether you use the built-in engine or OBS;
- a screenshot, if it shows the problem. Look at it first: it may show more than you want to publish.

Never put your stream key into an issue. For a security problem, read [SECURITY.md](SECURITY.md) instead.

## Suggest something

Open an issue and tell what you want to do, not only which button is missing. For anything larger than a small
correction, please ask before you write the code, so that no work is lost.

## Build and test

You need Windows 10 version 2004 or later and the .NET 10 SDK.

```
dotnet build Matsne.slnx
dotnet run --project tests\Matsne.Tests
```

To run only some of the tests, add a part of their name: `dotnet run --project tests\Matsne.Tests -- SetupTests`.
The README tells [what each project does](README.md#building-from-source) and how to build the installer.

## Send a change

1. Fork the repository and make a branch from `main`.
2. Keep the change to one thing.
3. Add a test when you correct a problem or add something that can be tested.
4. The build must have no warnings, and all tests must pass.
5. If people who use Matsne will notice the change, write it into [CHANGELOG.md](CHANGELOG.md) and, where it fits, into the README.
6. Open a pull request, and tell what changes and why.

A few things to keep in mind:

- Matsne uses no NuGet packages. Windows and .NET are enough.
- Whatever viewers see comes only from the windows that were chosen. A change must never let the desktop, a notification
  or another window into the picture.
- Write code that is easy to read: clear names, short methods, and a comment where the reason is not obvious.
- Texts in the program are plain English and speak of viewers and sessions.

## The version

The version is in one file, [MATSNE_VERSION](MATSNE_VERSION). The programs and the installer take it from there. It changes
only for a release, so please leave it as it is in a pull request.

## License

Matsne is under the [GNU GPL](LICENSE), version 3 or later. What you contribute comes under the same license.
