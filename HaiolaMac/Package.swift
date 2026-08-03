// swift-tools-version: 5.9
import PackageDescription

let package = Package(
    name: "HaiolaMac",
    platforms: [.macOS(.v14)],
    targets: [
        .executableTarget(
            name: "HaiolaMac",
            path: "Sources/HaiolaMac"
        )
    ]
)
