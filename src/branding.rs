use eframe::egui::{
    self, Color32, Context, FontData, FontDefinitions, FontFamily, IconData, RichText, TextStyle,
};
use image::ImageFormat;
use std::sync::Arc;
use windows_sys::Win32::UI::{Shell::ShellExecuteW, WindowsAndMessaging::SW_SHOWNORMAL};

const PROJECT_URL: &str = "https://github.com/1847bell/GPTAM";

pub(crate) fn icon() -> Arc<IconData> {
    let icon =
        image::load_from_memory_with_format(include_bytes!("../img/gptam.ico"), ImageFormat::Ico)
            .expect("valid GPTAM icon")
            .into_rgba8();
    Arc::new(IconData {
        width: icon.width(),
        height: icon.height(),
        rgba: icon.into_raw(),
    })
}

pub(crate) fn setup(ctx: &Context) -> egui::TextureHandle {
    let mut fonts = FontDefinitions::default();
    let font = "Noto Sans SC";
    fonts.font_data.insert(
        font.into(),
        Arc::new(FontData::from_static(include_bytes!(
            "../img/NotoSansSC.ttf"
        ))),
    );
    for family in [FontFamily::Proportional, FontFamily::Monospace] {
        fonts.families.entry(family).or_default().push(font.into());
    }
    ctx.set_fonts(fonts);
    // Keep black text legible even when Windows uses a dark theme.
    ctx.set_theme(egui::Theme::Light);
    ctx.style_mut(|style| {
        let visuals = &mut style.visuals;
        visuals.override_text_color = Some(Color32::BLACK);
        visuals.weak_text_color = Some(Color32::BLACK);
        visuals.widgets.active.fg_stroke.color = Color32::BLACK;
        visuals.selection.stroke.color = Color32::BLACK;
        visuals.error_fg_color = Color32::BLACK;
        visuals.disabled_alpha = 1.0;
        for (kind, size) in [
            (TextStyle::Body, 15.0),
            (TextStyle::Button, 15.0),
            (TextStyle::Small, 12.0),
        ] {
            style.text_styles.get_mut(&kind).unwrap().size = size;
        }
        style.spacing.item_spacing = egui::vec2(8.0, 8.0);
        style.spacing.button_padding = egui::vec2(10.0, 5.0);
        style.spacing.menu_margin = egui::Margin::same(9);
        style.interaction.selectable_labels = false;
    });
    let mark = image::load_from_memory_with_format(
        include_bytes!("../img/github-mark.png"),
        ImageFormat::Png,
    )
    .expect("valid GitHub icon")
    .into_rgba8();
    let size = [mark.width() as usize, mark.height() as usize];
    ctx.load_texture(
        "GitHub",
        egui::ColorImage::from_rgba_unmultiplied(size, mark.as_raw()),
        egui::TextureOptions::LINEAR,
    )
}

pub(crate) fn hint(ui: &mut egui::Ui, text: impl Into<String>) {
    ui.label(RichText::new(text).small().color(Color32::from_gray(102)));
}

pub(crate) fn footer(ui: &mut egui::Ui, mark: &egui::TextureHandle) -> bool {
    let mut failed = false;
    ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
        let image =
            egui::Image::new((mark.id(), egui::vec2(16.0, 16.0))).tint(ui.visuals().text_color());
        let button = ui.add(egui::Button::image(image).frame(false));
        button.widget_info(|| {
            egui::WidgetInfo::labeled(egui::WidgetType::Button, true, "GitHub 项目仓库")
        });
        if button.on_hover_text("GitHub 项目仓库").clicked() {
            failed = !open_website(PROJECT_URL);
        }
        ui.label(RichText::new("Copyright(C) 2026 Alex Niu").small().weak());
    });
    failed
}

pub(crate) fn open_website(url: &str) -> bool {
    let wide: Vec<_> = url.encode_utf16().chain([0]).collect();
    // A null verb selects the URL's registered default handler.
    let result = unsafe {
        ShellExecuteW(
            std::ptr::null_mut(),
            std::ptr::null(),
            wide.as_ptr(),
            std::ptr::null(),
            std::ptr::null(),
            SW_SHOWNORMAL,
        )
    };
    result as isize > 32
}
