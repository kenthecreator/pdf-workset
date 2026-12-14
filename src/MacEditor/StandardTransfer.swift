import AppKit
import PDFKit

extension Editor {
    // Keep editable objects out of the PDF stream. The standard editor draws them once.
    func exportStandard(to folder: URL) throws {
        guard let document, let source else { return }
        guard !document.isEncrypted else { throw CocoaError(.fileReadNoPermission) }
        let base = PDFDocument()
        var text = [[String: Any]](), shapes = [[String: Any]]()
        func hex(_ color: NSColor?) -> String {
            guard let rgb = color?.usingColorSpace(.sRGB) else { return "None" }
            return String(format: "#%02X%02X%02X", Int((rgb.redComponent*255).rounded()),
                          Int((rgb.greenComponent*255).rounded()), Int((rgb.blueComponent*255).rounded()))
        }
        for (i,page) in currentPages.enumerated() {
            guard let copy = page.copy() as? PDFPage,
                  copy.annotations.count == page.annotations.count else { throw CocoaError(.fileReadCorruptFile) }
            let crop = page.bounds(for: .cropBox)
            for (original,duplicate) in zip(page.annotations, copy.annotations) {
                guard let mark = original as? Markup else { continue }
                copy.removeAnnotation(duplicate)
                let style = mark.style
                let pose = MarkPose(style: style, bounds: mark.bounds)
                let x = pose.center.x - crop.minX, y = crop.maxY - pose.center.y
                let center: (CGFloat,CGFloat)
                switch (page.rotation + 360) % 360 {
                case 90: center = (crop.height-y,x)
                case 180: center = (crop.width-x,crop.height-y)
                case 270: center = (y,crop.width-x)
                default: center = (x,y)
                }
                var item: [String:Any] = [
                    "PageNumber": i+1, "X": center.0-pose.size.width/2, "Y": center.1-pose.size.height/2,
                    "Width": pose.size.width, "Height": pose.size.height,
                    "RotationDegrees": CGFloat(page.rotation) - style.radians*180 / .pi
                ]
                if let value = style.text {
                    item["Text"] = value
                    item["FontFamily"] = style.family
                    item["FontSize"] = style.size
                    item["IsBold"] = style.bold
                    item["IsUnderline"] = style.underline
                    item["TextColorHex"] = hex(style.color)
                    item["AddWhiteBox"] = style.background != nil
                    item["BackgroundColorHex"] = hex(style.background)
                    text.append(item)
                } else {
                    switch style.shape {
                    case .rectangle: item["ShapeType"] = "Rectangle"
                    case .rounded: item["ShapeType"] = "RoundedRectangle"
                    case .ellipse: item["ShapeType"] = "Ellipse"
                    case .line: item["ShapeType"] = "Line"
                    }
                    item["CornerRadius"] = style.radius
                    item["StrokeColorHex"] = hex(style.color)
                    item["FillColorHex"] = hex(style.background)
                    item["StrokeThickness"] = style.thickness
                    shapes.append(item)
                }
            }
            base.insert(copy, at: i)
        }
        base.documentAttributes = document.documentAttributes
        let attributes = document.documentAttributes ?? [:]
        let properties: [String:Any] = [
            "Title": attributes[PDFDocumentAttribute.titleAttribute] as? String ?? "",
            "Author": attributes[PDFDocumentAttribute.authorAttribute] as? String ?? "",
            "Subject": attributes[PDFDocumentAttribute.subjectAttribute] as? String ?? "",
            "Keywords": (attributes[PDFDocumentAttribute.keywordsAttribute] as? [String])?.joined(separator: ", ") ?? "",
            "MatchFilename": attributes[PDFDocumentAttribute.titleAttribute] == nil
        ]
        let payload: [String:Any] = ["Source": source.path, "Text": text, "Shapes": shapes,
                                    "Index": index, "Properties": properties]
        guard let data = base.dataRepresentation() else { throw CocoaError(.fileWriteUnknown) }
        try FontStreamLength.repaired(data).write(to: folder.appendingPathComponent(source.lastPathComponent), options: .atomic)
        try JSONSerialization.data(withJSONObject: payload).write(to: folder.appendingPathComponent("objects.json"), options: .atomic)
    }
}
