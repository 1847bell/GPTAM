use chrono::{Local, NaiveDate, Utc};
use eframe::egui::{self, Button, Context, Frame, Modal, RichText, TextEdit, Ui};
use std::time::Duration;
use zeroize::{Zeroize, Zeroizing};

use crate::{
    amount, branding, calendar,
    store::{self, Details, Kind, Purchase, Store},
    totp,
};

pub(crate) enum Outcome {
    Open,
    Closed,
    Saved(i64),
}

pub(crate) struct Editor {
    id: Option<i64>,
    kind: Kind,
    username: String,
    password: String,
    secret: String,
    key: Option<Zeroizing<Vec<u8>>>,
    code: String,
    url: String,
    note: String,
    note_edited: bool,
    date: Option<NaiveDate>,
    amount: String,
    reveal: bool,
    feedback: Option<(&'static str, bool)>,
}

impl Editor {
    pub(crate) fn new(existing: Option<(i64, Details, Purchase, String)>) -> Self {
        let mut editor = Self {
            id: None,
            kind: Kind::Credentials,
            username: String::new(),
            password: String::new(),
            secret: String::new(),
            key: None,
            code: String::new(),
            url: String::new(),
            note: String::new(),
            note_edited: false,
            date: Some(Local::now().date_naive()),
            amount: String::new(),
            reveal: false,
            feedback: None,
        };
        if let Some((id, details, purchase, note)) = existing {
            editor.id = Some(id);
            editor.note = note;
            editor.date = purchase.date;
            if let Some(cents) = purchase.cents {
                editor.amount = amount::format_cents(i128::from(cents));
            }
            match details {
                Details::Credentials {
                    username,
                    password,
                    totp_secret,
                } => {
                    editor.username = username;
                    editor.password = password;
                    editor.key = totp::key(&totp_secret);
                    editor.secret = totp_secret;
                }
                Details::Extraction { code, url } => {
                    editor.kind = Kind::Extraction;
                    editor.code = code;
                    editor.url = url;
                }
            }
        }
        editor
    }

    pub(crate) fn show(&mut self, ctx: &Context, store: &Store) -> Outcome {
        let modal = Modal::new(egui::Id::new("account-editor")).show(ctx, |ui| {
            ui.set_width((ctx.content_rect().width() - 54.0).clamp(360.0, 550.0));
            ui.heading(if self.id.is_none() {
                "新增账号"
            } else {
                "账号详情"
            });
            ui.separator();
            egui::ScrollArea::vertical()
                .max_height((ctx.content_rect().height() - 154.0).max(180.0))
                .show(ui, |ui| {
                    let previous_kind = self.kind;
                    ui.horizontal(|ui| {
                        ui.label("账号类型");
                        if self.id.is_none() {
                            ui.selectable_value(&mut self.kind, Kind::Credentials, "账号密码");
                            ui.selectable_value(&mut self.kind, Kind::Extraction, "反代");
                        } else {
                            ui.strong(self.kind.label());
                        }
                    });
                    if self.kind != previous_kind {
                        self.update_default_note();
                    }
                    match self.kind {
                        Kind::Credentials => self.credentials(ui),
                        Kind::Extraction => self.extraction(ui),
                    }
                    if field(ui, "备注", &mut self.note, "必填", false, None).0 {
                        self.note_edited = true;
                        self.feedback = None;
                    }
                    ui.separator();
                    ui.columns(2, |cols| {
                        cols[0].label("购买日期（可空）");
                        if calendar::date_picker(&mut cols[0], "purchase-date", &mut self.date) {
                            self.feedback = None;
                        }
                        if field(
                            &mut cols[1],
                            "购买金额（可空）",
                            &mut self.amount,
                            "最多两位小数",
                            false,
                            None,
                        )
                        .0
                        {
                            self.feedback = None;
                        }
                    });
                });
            if let Some((text, error)) = self.feedback {
                let text = if error {
                    RichText::new(text).color(ui.visuals().error_fg_color)
                } else {
                    RichText::new(text).weak()
                };
                ui.label(text);
            } else {
                ui.add_space(ui.text_style_height(&egui::TextStyle::Body));
            }
            ui.separator();
            ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
                if ui.add(Button::new("保存").selected(true)).clicked() {
                    match self.save(store) {
                        Ok(id) => return Outcome::Saved(id),
                        Err(error) => self.feedback = Some((error, true)),
                    }
                }
                if ui.button("取消").clicked() {
                    Outcome::Closed
                } else {
                    Outcome::Open
                }
            })
            .inner
        });
        if modal.should_close() {
            Outcome::Closed
        } else {
            modal.inner
        }
    }

    fn credentials(&mut self, ui: &mut Ui) {
        let (edited, copied) = field(
            ui,
            "账号",
            &mut self.username,
            "邮箱或用户名",
            false,
            Some("复制账号"),
        );
        self.field_feedback(edited, copied, "已复制账号");
        let (edited, copied) = field(
            ui,
            "密码",
            &mut self.password,
            "",
            !self.reveal,
            Some("复制密码"),
        );
        self.field_feedback(edited, copied, "已复制密码");
        if field(
            ui,
            "2FA 密钥",
            &mut self.secret,
            "Base32 共享密钥",
            !self.reveal,
            None,
        )
        .0
        {
            self.key = totp::key(&self.secret);
            self.feedback = None;
        }
        ui.checkbox(&mut self.reveal, "显示密码和 2FA 密钥");
        let now = Utc::now();
        let second = now.timestamp();
        let code = self
            .key
            .as_ref()
            .map(|key| format!("{:06}", totp::code(key, second)));
        let code_color = egui::Color32::from_rgb(0x0C, 0x62, 0x5A);
        Frame::new()
            .fill(egui::Color32::from_rgb(0xE6, 0xF4, 0xF2))
            .corner_radius(8)
            .inner_margin(12)
            .show(ui, |ui| {
                ui.horizontal(|ui| {
                    ui.vertical(|ui| {
                        ui.colored_label(code_color, "2FA 验证码");
                        ui.label(
                            RichText::new(code.as_deref().unwrap_or("------"))
                                .monospace()
                                .strong()
                                .size(25.0)
                                .color(code_color),
                        );
                        if code.is_some() {
                            ui.colored_label(
                                code_color,
                                format!("{} 秒后刷新", 30 - second.rem_euclid(30)),
                            );
                            ui.ctx()
                                .request_repaint_after(Duration::from_millis(u64::from(
                                    1000 - now.timestamp_subsec_millis(),
                                )));
                        } else {
                            let status = if self.secret.trim().is_empty() {
                                "输入密钥后自动生成"
                            } else {
                                "Base32 密钥格式无效"
                            };
                            ui.colored_label(code_color, status);
                        }
                    });
                    ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
                        if ui
                            .add_enabled(
                                code.is_some(),
                                Button::new("复制验证码").fill(egui::Color32::WHITE),
                            )
                            .clicked()
                            && let Some(key) = &self.key
                        {
                            let current = totp::code(key, Utc::now().timestamp());
                            ui.ctx().copy_text(format!("{current:06}"));
                            self.feedback = Some(("已复制验证码", false));
                        }
                    });
                });
            });
    }

    fn extraction(&mut self, ui: &mut Ui) {
        let (edited, copied) = field(ui, "提取码", &mut self.code, "", false, Some("复制提取码"));
        self.field_feedback(edited, copied, "已复制提取码");
        if field(
            ui,
            "提取网址",
            &mut self.url,
            "https://example.com/",
            false,
            None,
        )
        .0
        {
            self.feedback = None;
            self.update_default_note();
        }
        ui.horizontal(|ui| {
            if ui.button("打开提取网址 ↗").clicked() {
                self.feedback = Some(match store::website(self.url.trim()) {
                    Some(url) if branding::open_website(url.as_str()) => {
                        ("已将网址交给默认浏览器", false)
                    }
                    Some(_) => ("无法打开默认浏览器。可复制网址后手动打开", true),
                    None => ("请输入完整的 HTTP 或 HTTPS 网址", true),
                });
            }
            if ui
                .add_enabled(!self.url.trim().is_empty(), Button::new("复制网址"))
                .clicked()
            {
                ui.ctx().copy_text(self.url.trim().to_owned());
                self.feedback = Some(("已复制网址", false));
            }
        });
    }

    fn update_default_note(&mut self) {
        if self.id.is_some() || self.note_edited {
            return;
        }
        self.note.clear();
        if self.kind == Kind::Extraction
            && let Some(url) = store::website(&self.url)
            && let Some(host) = url.host_str()
        {
            self.note
                .push_str(host.trim_start_matches('[').trim_end_matches(']'));
        }
    }

    fn field_feedback(&mut self, edited: bool, copied: bool, message: &'static str) {
        if copied {
            self.feedback = Some((message, false));
        } else if edited {
            self.feedback = None;
        }
    }

    fn save(&self, store: &Store) -> Result<i64, &'static str> {
        let note = self.note.trim();
        if note.is_empty() {
            return Err("请输入备注");
        }
        let cents = amount::parse_cents(&self.amount)?;
        let details = match self.kind {
            Kind::Credentials => {
                let username = self.username.trim();
                if username.is_empty() || self.password.is_empty() {
                    return Err("请输入账号和密码");
                }
                if self.key.is_none() {
                    return Err("请输入有效的 Base32 2FA 密钥");
                }
                Details::Credentials {
                    username: username.to_owned(),
                    password: self.password.clone(),
                    totp_secret: self.secret.trim().to_owned(),
                }
            }
            Kind::Extraction => {
                let (code, url) = (self.code.trim(), self.url.trim());
                if code.is_empty() || store::website(url).is_none() {
                    return Err("请输入提取码和完整的 HTTP 或 HTTPS 网址");
                }
                Details::Extraction {
                    code: code.to_owned(),
                    url: url.to_owned(),
                }
            }
        };
        let result = store.save(
            self.id,
            &details,
            Purchase {
                date: self.date,
                cents,
            },
            note,
        );
        match details {
            Details::Credentials {
                mut password,
                mut totp_secret,
                ..
            } => {
                password.zeroize();
                totp_secret.zeroize();
            }
            Details::Extraction { mut code, mut url } => {
                code.zeroize();
                url.zeroize();
            }
        }
        result.map_err(|_| "保存失败。请检查本地数据库是否可写，已有账号请重新打开后再试")
    }
}

impl Drop for Editor {
    fn drop(&mut self) {
        self.password.zeroize();
        self.secret.zeroize();
        self.code.zeroize();
        self.url.zeroize();
    }
}

fn field(
    ui: &mut Ui,
    name: &str,
    value: &mut String,
    hint: &str,
    hide: bool,
    copy: Option<&str>,
) -> (bool, bool) {
    let label = ui.label(name);
    ui.horizontal(|ui| {
        let editor_width = ui.available_width() - if copy.is_some() { 116.0 } else { 0.0 };
        let edit = ui
            .add_sized(
                [editor_width, 29.0],
                TextEdit::singleline(value).password(hide).hint_text(hint),
            )
            .labelled_by(label.id);
        if matches!(name, "密码" | "2FA 密钥" | "提取码" | "提取网址")
            && let Some(mut state) = TextEdit::load_state(ui.ctx(), edit.id)
        {
            state.clear_undoer();
            TextEdit::store_state(ui.ctx(), edit.id, state);
        }
        let copied = copy.is_some_and(|action| {
            let text = if name == "密码" {
                value.as_str()
            } else {
                value.trim()
            };
            if ui
                .add_enabled(!text.is_empty(), Button::new(action))
                .clicked()
            {
                ui.ctx().copy_text(text.to_owned());
                true
            } else {
                false
            }
        });
        (edit.changed(), copied)
    })
    .inner
}
