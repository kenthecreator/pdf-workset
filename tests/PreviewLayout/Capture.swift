import AppKit
import PDFKit

// Render the same empty window and three-page fixture as the Windows GUI check.
@main
struct Capture {
    @MainActor static func main() throws {
        let app = NSApplication.shared
        app.setActivationPolicy(.regular)
        app.applicationIconImage = NSImage(contentsOfFile: "src/PDFWorkset/Assets/AppIcon.png")
        app.finishLaunching()
        let editor = Editor()
        editor.setup()
        editor.window.appearance = NSAppearance(named: .aqua)
        editor.window.makeKeyAndOrderFront(nil)
        let output = URL(fileURLWithPath: CommandLine.arguments[1], isDirectory: true)
        func capture(_ name: String) throws {
            RunLoop.current.run(until: Date().addingTimeInterval(0.35))
            guard let view = editor.window.contentView else { throw CocoaError(.fileReadUnknown) }
            view.layoutSubtreeIfNeeded()
            guard let bitmap = view.bitmapImageRepForCachingDisplay(in: view.bounds) else { throw CocoaError(.fileWriteUnknown) }
            view.cacheDisplay(in: view.bounds, to: bitmap)
            guard let data = bitmap.representation(using: .png, properties: [:]) else { throw CocoaError(.fileWriteUnknown) }
            try data.write(to: output.appendingPathComponent("mac-preview-" + name + ".png"))
        }
        try capture("empty")
        let sample = output.appendingPathComponent("selection-preview.pdf")
        let doc = PDFDocument()
        for n in 0..<3 {
            let page = PDFPage()
            page.setBounds(CGRect(x: 0, y: 0, width: 595, height: 842), for: .mediaBox)
            doc.insert(page, at: n)
        }
        guard doc.write(to: sample) else { throw CocoaError(.fileWriteUnknown) }
        editor.load(sample)
        for (mode, name) in ["edit", "convert", "ocr", "inspector"].enumerated() {
            editor.modes.selectedSegment = mode % 3
            editor.changeMode()
            if mode == 3 { editor.inspector.setOpen(true) }
            try capture(name)
        }
        try FileManager.default.removeItem(at: sample)
    }
}
