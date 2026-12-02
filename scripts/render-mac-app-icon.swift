import CoreGraphics
import Foundation
import ImageIO
import UniformTypeIdentifiers

let sourceURL = URL(fileURLWithPath: CommandLine.arguments[1])
let outputURL = URL(fileURLWithPath: CommandLine.arguments[2])

enum IconRenderError: Error {
    case cannotReadSource
    case cannotRenderIcon
    case cannotWriteIcon
}

guard let source = CGImageSourceCreateWithURL(sourceURL as CFURL, nil),
      let cat = CGImageSourceCreateImageAtIndex(source, 0, nil) else {
    throw IconRenderError.cannotReadSource
}

let size = 1024
let colorSpace = CGColorSpace(name: CGColorSpace.sRGB)!
guard let context = CGContext(data: nil, width: size, height: size, bitsPerComponent: 8,
                              bytesPerRow: 0, space: colorSpace,
                              bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue),
      let gradient = CGGradient(colorSpace: colorSpace, colorComponents: [
        237.0 / 255, 241.0 / 255, 244.0 / 255, 1,
        220.0 / 255, 227.0 / 255, 233.0 / 255, 1,
      ], locations: [0, 1], count: 2) else {
    throw IconRenderError.cannotRenderIcon
}

// Use the macOS icon grid so Finder can display the supplied plate directly.
let plate = CGRect(x: 100, y: 100, width: 824, height: 824)
let outline = CGPath(roundedRect: plate, cornerWidth: 185, cornerHeight: 185, transform: nil)
context.addPath(outline)
context.clip()
context.drawLinearGradient(gradient, start: CGPoint(x: plate.midX, y: plate.maxY),
                           end: CGPoint(x: plate.midX, y: plate.minY), options: [])

context.interpolationQuality = .high
context.draw(cat, in: CGRect(x: 80, y: 116, width: 800, height: 800))

guard let icon = context.makeImage(),
      let destination = CGImageDestinationCreateWithURL(outputURL as CFURL, UTType.png.identifier as CFString,
                                                        1, nil) else {
    throw IconRenderError.cannotWriteIcon
}
CGImageDestinationAddImage(destination, icon, nil)
guard CGImageDestinationFinalize(destination) else { throw IconRenderError.cannotWriteIcon }
