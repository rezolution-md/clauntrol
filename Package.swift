// swift-tools-version:6.0
import PackageDescription

let package = Package(
    name: "Clauntrol",
    platforms: [.macOS(.v14)],
    targets: [
        .target(name: "ClauntrolCore", swiftSettings: [.swiftLanguageMode(.v5)]),
        .executableTarget(name: "Clauntrol", dependencies: ["ClauntrolCore"], swiftSettings: [.swiftLanguageMode(.v5)]),
        .testTarget(name: "ClauntrolCoreTests", dependencies: ["ClauntrolCore"], swiftSettings: [.swiftLanguageMode(.v5)]),
    ]
)
