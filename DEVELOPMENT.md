# Building and testing

This page covers the Mac app and Hermes plugin. For Windows, see [Windows/README.md](Windows/README.md).

The Xcode project is included. The app uses Apple's SDKs (including SwiftUI, EventKit, AppKit, MapKit and CryptoKit) and the local `Sync` package. This package contains edit conflict checks, not a server. No remote Swift packages are required. XcodeGen is only needed to regenerate the project from `project.yml`.

From the root on a Mac, with Xcode selected, use a fresh build directory:

```sh
xcodebuild -project Almanac.xcodeproj -scheme Almanac -configuration Debug -destination 'platform=macOS' -derivedDataPath build/dd -disableAutomaticPackageResolution -skipPackageUpdates CODE_SIGNING_ALLOWED=NO CODE_SIGNING_REQUIRED=NO CODE_SIGN_IDENTITY= build-for-testing
xcrun xctest build/dd/Build/Products/Debug/AlmanacTests.xctest
swift test --build-system native --package-path Sync
```

The release download is a universal build, signed ad hoc and not notarized:

```sh
xcodebuild -project Almanac.xcodeproj -scheme Almanac -configuration Release -destination 'generic/platform=macOS' -derivedDataPath build/release -disableAutomaticPackageResolution -skipPackageUpdates ONLY_ACTIVE_ARCH=NO ARCHS='arm64 x86_64' CODE_SIGN_IDENTITY=- CODE_SIGN_INJECT_BASE_ENTITLEMENTS=NO build
```

The plugin uses Hermes's Python environment, FastAPI and multipart uploads. For tests, use an existing Hermes checkout and its Python with pytest, PyYAML and httpx. Set `ALMANAC_APPROVAL_HERMES_SOURCE` to the checkout. Run `python -B -m pytest -q -p no:cacheprovider --basetemp build/bridge-tests Bridge/almanac/tests` with a fresh disposable base directory; pytest clears that directory. The watchdog uses swiftc. Approval cases use isolated subprocesses and synthetic calendars.

For the panel tests, copy `Bridge/almanac/desktop/tests/*.mjs` and `Bridge/almanac/desktop/plugin.js` (as `plugin.mjs`) into a disposable directory with React 19, react-dom, jsdom and @playwright/test available. Run there with Node 24 and Chrome:

```sh
node --import ./register.mjs test-panel.mjs ./plugin.mjs
node --import ./register.mjs test-dates.mjs ./plugin.mjs
node --import ./register.mjs test-timeouts.mjs ./plugin.mjs
node browser-gestures.mjs ./plugin.mjs
```

The browser harness uses a local test page with synthetic data and a stand-in confirmation dialog. The screenshot in the README comes from that harness, not a personal calendar. These tests do not prove macOS permissions, live calendar changes, real routing, plugin installation or remote-client compatibility.
