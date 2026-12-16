#![cfg_attr(not(debug_assertions), windows_subsystem = "windows")]

mod amount;
mod app;
mod branding;
mod calendar;
mod editor;
mod finance;
mod store;
mod totp;

use anyhow::{Context, Result};
use eframe::egui;
use std::path::PathBuf;
use windows_sys::Win32::UI::WindowsAndMessaging::{MB_ICONERROR, MessageBoxW};

fn main() {
    if let Err(error) = run() {
        let text: Vec<_> = format!("无法启动 GPTAM。\n{error}")
            .encode_utf16()
            .chain([0])
            .collect();
        let title: Vec<_> = "GPTAM".encode_utf16().chain([0]).collect();
        // The strings are nul-terminated and live until the native dialog closes.
        unsafe {
            MessageBoxW(
                std::ptr::null_mut(),
                text.as_ptr(),
                title.as_ptr(),
                MB_ICONERROR,
            )
        };
    }
}

fn run() -> Result<()> {
    let local =
        std::env::var_os("LOCALAPPDATA").context("无法确定当前 Windows 用户的本地数据目录。")?;
    let path = PathBuf::from(local)
        .join("GPTAccountManager")
        .join("accounts.db");
    let native = eframe::NativeOptions {
        viewport: egui::ViewportBuilder::default()
            .with_inner_size([800.0, 630.0])
            .with_min_inner_size([560.0, 460.0])
            .with_icon(branding::icon()),
        centered: true,
        ..Default::default()
    };
    eframe::run_native(
        "GPTAM",
        native,
        Box::new(move |cc| {
            Ok(Box::new(app::App::new(
                &cc.egui_ctx,
                store::Store::new(path),
            )))
        }),
    )
    .map_err(|error| anyhow::anyhow!("{error}"))
}
