// swift-tools-version:5.9
import PackageDescription

let package = Package(
    name: "AlmanacSync", platforms: [.macOS("15.0")],
    products: [.library(name: "AlmanacSyncKit", targets: ["AlmanacSyncKit"])],
    targets: [
        .target(name: "AlmanacSyncKit"),
        .testTarget(name: "AlmanacSyncTests", dependencies: ["AlmanacSyncKit"]),
    ]
)
