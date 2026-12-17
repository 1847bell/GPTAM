use chrono::Local;
use eframe::egui::{self, Button, Context, Modal, RichText, Ui};
use egui_extras::{Column, TableBuilder};

use crate::{
    branding,
    editor::{Editor, Outcome},
    finance::Finance,
    store::{Account, Store},
};

#[derive(Clone, Copy, PartialEq)]
enum Tab {
    Accounts,
    Archive,
    Finance,
}

enum Dialog {
    Editor(Box<Editor>),
    Settings(Settings),
    Confirm(Confirm),
}

struct Settings {
    days: String,
    error: Option<&'static str>,
}

struct Confirm {
    title: &'static str,
    message: String,
    label: &'static str,
    action: Action,
}

const ARCHIVE_REASONS: [&str; 4] = ["到期", "封禁", "401", "其他"];

enum Action {
    Archive(i64, &'static str),
    DeleteAccount(i64),
    DeleteDatabase(Settings),
}

pub(crate) struct App {
    store: Store,
    ready: bool,
    tab: Tab,
    accounts: Vec<Account>,
    selected: Option<i64>,
    finance: Finance,
    retention: Option<u32>,
    dialog: Option<Dialog>,
    message: Option<(&'static str, bool)>,
    github: egui::TextureHandle,
}

impl App {
    pub(crate) fn new(ctx: &Context, store: Store) -> Self {
        let ready = store.initialize(Local::now().date_naive()).is_ok();
        let mut app = Self {
            store,
            ready,
            tab: Tab::Accounts,
            accounts: Vec::new(),
            selected: None,
            finance: Finance::default(),
            retention: None,
            dialog: None,
            message: None,
            github: branding::setup(ctx),
        };
        if ready {
            app.refresh(None);
        } else {
            app.message = Some((
                "无法打开本地账号数据库。请检查文件权限或数据库版本后重新启动",
                true,
            ));
        }
        app
    }

    fn refresh(&mut self, selected: Option<i64>) {
        self.message = None;
        self.finance.invalidate();
        if self.tab == Tab::Archive {
            self.retention = self.store.retention_days().ok();
        }
        if self.tab == Tab::Finance {
            return;
        }
        match self.store.list(self.tab == Tab::Archive) {
            Ok(rows) => self.accounts = rows,
            Err(_) => {
                self.accounts.clear();
                self.message = Some(("无法读取账号列表", true));
            }
        }
        self.selected = selected.filter(|id| self.accounts.iter().any(|account| account.id == *id));
    }

    fn header(&mut self, ui: &mut Ui) {
        ui.horizontal(|ui| {
            ui.label(RichText::new("账号管理器").size(27.0).strong());
            ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
                if self.tab == Tab::Accounts
                    && ui
                        .add_enabled(self.ready, Button::new("＋ 新增账号").selected(true))
                        .clicked()
                {
                    self.open_editor(None);
                }
                if ui.add_enabled(self.ready, Button::new("设置")).clicked() {
                    match self.store.retention_days() {
                        Ok(days) => {
                            self.dialog = Some(Dialog::Settings(Settings {
                                days: days.to_string(),
                                error: None,
                            }))
                        }
                        Err(_) => self.message = Some(("无法读取归档设置", true)),
                    }
                }
            });
        });
        ui.horizontal(|ui| {
            for (tab, label) in [
                (Tab::Accounts, "账号"),
                (Tab::Archive, "已归档"),
                (Tab::Finance, "财务统计"),
            ] {
                if ui
                    .add_enabled(self.ready, Button::selectable(self.tab == tab, label))
                    .clicked()
                    && self.tab != tab
                {
                    self.tab = tab;
                    self.refresh(None);
                }
            }
        });
        ui.separator();
    }

    fn show_accounts(&mut self, ui: &mut Ui) {
        let archived = self.tab == Tab::Archive;
        if archived {
            match self.retention {
                Some(0) => branding::hint(ui, "已关闭归档自动删除"),
                Some(days) => branding::hint(
                    ui,
                    format!("归档超过 {days} 天的账号会在当天首次启动时删除"),
                ),
                None => {
                    ui.label("无法读取归档设置");
                }
            }
        } else {
            branding::hint(ui, "双击列表中的条目查看详情");
        }
        let height = (ui.available_height() - 45.0).max(90.0);
        let mut open = None;
        ui.allocate_ui_with_layout(
            egui::vec2(ui.available_width(), height),
            egui::Layout::top_down(egui::Align::Min),
            |ui| {
                ui.set_min_height(height);
                let mut table = TableBuilder::new(ui)
                    .id_salt(("accounts", archived))
                    .striped(true)
                    .sense(egui::Sense::click())
                    .min_scrolled_height(0.0)
                    .max_scroll_height((height - 34.0).max(0.0))
                    .auto_shrink([false, false])
                    .cell_layout(egui::Layout::left_to_right(egui::Align::Center))
                    .column(Column::remainder().clip(true))
                    .column(Column::exact(112.0));
                if archived {
                    table = table.column(Column::exact(100.0));
                }
                table
                    .header(28.0, |mut header| {
                        header.col(|ui| {
                            ui.strong("账号/备注");
                        });
                        header.col(|ui| {
                            ui.strong("类型");
                        });
                        if archived {
                            header.col(|ui| {
                                ui.strong("归档原因");
                            });
                        }
                    })
                    .body(|body| {
                        body.rows(31.0, self.accounts.len(), |mut row| {
                            let account = &self.accounts[row.index()];
                            row.set_selected(self.selected == Some(account.id));
                            row.col(|ui| {
                                ui.add(egui::Label::new(&account.name).truncate());
                            });
                            row.col(|ui| {
                                ui.weak(account.kind.label());
                            });
                            if archived {
                                row.col(|ui| {
                                    ui.label(account.archive_reason.as_deref().unwrap_or("—"));
                                });
                            }
                            let response = row.response();
                            if response.clicked() {
                                self.selected = Some(account.id);
                                response.request_focus();
                                self.message = None;
                            }
                            if response.double_clicked()
                                || (response.has_focus()
                                    && response.ctx.input_mut(|input| {
                                        input.consume_key(egui::Modifiers::NONE, egui::Key::Enter)
                                    }))
                            {
                                open = Some(account.id);
                            }
                        });
                    });
                if self.accounts.is_empty() && self.message.is_none() {
                    ui.add_space(22.0);
                    ui.vertical_centered(|ui| {
                        ui.label(if archived {
                            "还没有已归档账号"
                        } else {
                            "还没有保存账号"
                        });
                        if !archived {
                            ui.weak("点击「新增账号」保存第一条记录");
                        }
                    });
                }
            },
        );
        ui.separator();
        ui.horizontal(|ui| {
            if let Some((message, error)) = self.message {
                feedback(ui, message, error);
            } else {
                ui.weak(format!(
                    "共 {} 条{}账号",
                    self.accounts.len(),
                    if archived { "已归档" } else { "" }
                ));
            }
            ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
                let selected = self
                    .accounts
                    .iter()
                    .find(|account| Some(account.id) == self.selected);
                if ui
                    .add_enabled(selected.is_some(), Button::new("查看详情"))
                    .clicked()
                {
                    open = self.selected;
                }
                if archived {
                    if ui
                        .add_enabled(selected.is_some(), Button::new("删除"))
                        .clicked()
                        && let Some(account) = selected
                    {
                        self.dialog = Some(Dialog::Confirm(Confirm {
                            title: "删除归档账号",
                            message: format!("确定永久删除「{}」？此操作不可回退", account.name),
                            label: "确认删除",
                            action: Action::DeleteAccount(account.id),
                        }));
                    }
                    if ui
                        .add_enabled(selected.is_some(), Button::new("移出归档"))
                        .clicked()
                        && let Some(id) = self.selected
                    {
                        let result = self.store.restore(id);
                        self.finish_change(result, "已移出归档，可在「账号」中查看");
                    }
                } else if ui
                    .add_enabled(selected.is_some(), Button::new("归档"))
                    .clicked()
                    && let Some(account) = selected
                {
                    self.dialog = Some(Dialog::Confirm(Confirm {
                        title: "归档账号",
                        message: format!("确定将「{}」移到已归档？", account.name),
                        label: "确认归档",
                        action: Action::Archive(account.id, ARCHIVE_REASONS[0]),
                    }));
                }
            });
        });
        if let Some(id) = open {
            self.open_editor(Some(id));
        }
    }

    fn open_editor(&mut self, id: Option<i64>) {
        let entry = match id {
            None => None,
            Some(id) => match self.store.read(id) {
                Ok(Some((details, purchase, note))) => Some((id, details, purchase, note)),
                Ok(None) => {
                    self.refresh(None);
                    self.message = Some(("这条账号已不存在", true));
                    return;
                }
                Err(_) => {
                    self.message = Some((
                        "无法读取账号。请确认当前 Windows 用户可以访问此数据库",
                        true,
                    ));
                    return;
                }
            },
        };
        self.dialog = Some(Dialog::Editor(Box::new(Editor::new(entry))));
    }

    fn finish_change(&mut self, result: anyhow::Result<bool>, done: &'static str) {
        self.message = Some(match result {
            Ok(changed) => {
                self.refresh(None);
                if self.message.is_some() {
                    return;
                }
                if changed {
                    (done, false)
                } else {
                    ("这条账号的状态已变更，请查看当前列表", true)
                }
            }
            Err(_) => ("无法更新账号列表。请切换视图后重试", true),
        });
    }

    fn show_dialog(&mut self, ctx: &Context) {
        let Some(dialog) = self.dialog.take() else {
            return;
        };
        self.dialog = match dialog {
            Dialog::Editor(mut editor) => match editor.show(ctx, &self.store) {
                Outcome::Open => Some(Dialog::Editor(editor)),
                Outcome::Closed => None,
                Outcome::Saved(id) => { self.refresh(Some(id)); None }
            },
            Dialog::Settings(mut form) => match form.show(ctx, &self.store) {
                SettingsOutcome::Open => Some(Dialog::Settings(form)),
                SettingsOutcome::Closed => None,
                SettingsOutcome::Saved(days) => { self.retention = Some(days); None }
                SettingsOutcome::Delete => Some(Dialog::Confirm(Confirm {
                    title: "删除数据库文件",
                    message: "删除数据库文件并退出程序，此操作方便您卸载软件或初始化数据库，该操作不可回退".into(),
                    label: "删除并退出",
                    action: Action::DeleteDatabase(form),
                })),
            },
            Dialog::Confirm(mut confirm) => match confirm.show(ctx) {
                None => Some(Dialog::Confirm(confirm)),
                Some(false) => match confirm.action {
                    Action::DeleteDatabase(form) => Some(Dialog::Settings(form)),
                    _ => None,
                },
                Some(true) => match confirm.action {
                    Action::Archive(id, reason) => {
                        let result = self.store.archive(id, Local::now().date_naive(), reason);
                        self.finish_change(result, "已归档，可在「已归档」中查看");
                        None
                    }
                    Action::DeleteAccount(id) => {
                        let result = self.store.delete_archived(id);
                        self.finish_change(result, "已删除归档账号");
                        None
                    }
                    Action::DeleteDatabase(mut form) => match self.store.delete_database() {
                        Ok(()) => { ctx.send_viewport_cmd(egui::ViewportCommand::Close); None }
                        Err(_) => {
                            form.error = Some("无法删除数据库，请关闭正在使用该文件的程序并检查权限");
                            Some(Dialog::Settings(form))
                        }
                    },
                },
            },
        };
    }
}

impl eframe::App for App {
    fn update(&mut self, ctx: &Context, _: &mut eframe::Frame) {
        egui::TopBottomPanel::bottom("copyright").show(ctx, |ui| {
            if branding::footer(ui, &self.github) {
                self.message = Some(("无法打开默认浏览器", true));
            }
        });
        egui::CentralPanel::default()
            .frame(egui::Frame::central_panel(&ctx.style()).inner_margin(egui::Margin::same(20)))
            .show(ctx, |ui| {
                self.header(ui);
                if self.ready && self.tab == Tab::Finance {
                    if let Some((message, error)) = self.message {
                        feedback(ui, message, error);
                    }
                    self.finance.show(ui, &self.store);
                } else if self.ready {
                    self.show_accounts(ui);
                } else if let Some((message, error)) = self.message {
                    feedback(ui, message, error);
                }
            });
        self.show_dialog(ctx);
    }
}

fn feedback(ui: &mut Ui, message: &str, error: bool) {
    if error {
        ui.colored_label(ui.visuals().error_fg_color, message);
    } else {
        ui.weak(message);
    }
}

enum SettingsOutcome {
    Open,
    Closed,
    Saved(u32),
    Delete,
}

impl Settings {
    fn show(&mut self, ctx: &Context, store: &Store) -> SettingsOutcome {
        let response = Modal::new(egui::Id::new("settings")).show(ctx, |ui| {
            ui.set_width(390.0);
            ui.heading("设置");
            ui.separator();
            let label = ui.label("归档保留天数");
            if ui
                .add(egui::TextEdit::singleline(&mut self.days).desired_width(130.0))
                .labelled_by(label.id)
                .changed()
            {
                self.error = None;
            }
            ui.weak("设为 0 可关闭归档自动删除");
            if let Some(error) = self.error {
                feedback(ui, error, true);
            }
            ui.separator();
            ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
                if ui.add(Button::new("保存设置").selected(true)).clicked() {
                    let value = self.days.trim();
                    match value.parse::<u32>() {
                        Ok(days)
                            if days <= i32::MAX as u32
                                && value.bytes().all(|b| b.is_ascii_digit()) =>
                        {
                            if store.set_retention_days(days).is_ok() {
                                return SettingsOutcome::Saved(days);
                            }
                            self.error = Some("无法保存设置，请检查数据库是否可写");
                        }
                        _ => self.error = Some("请输入 0 至 2147483647 的整数天数"),
                    }
                }
                if ui.button("取消").clicked() {
                    return SettingsOutcome::Closed;
                }
                if ui
                    .button(RichText::new("删除数据库文件").color(ui.visuals().error_fg_color))
                    .clicked()
                {
                    return SettingsOutcome::Delete;
                }
                SettingsOutcome::Open
            })
            .inner
        });
        if response.should_close() {
            SettingsOutcome::Closed
        } else {
            response.inner
        }
    }
}

impl Confirm {
    fn show(&mut self, ctx: &Context) -> Option<bool> {
        let modal = Modal::new(egui::Id::new("confirm")).show(ctx, |ui| {
            ui.set_width(390.0);
            ui.heading(self.title);
            ui.label(&self.message);
            if let Action::Archive(_, reason) = &mut self.action {
                ui.horizontal_wrapped(|ui| {
                    ui.label("归档原因");
                    for option in ARCHIVE_REASONS {
                        ui.radio_value(reason, option, option);
                    }
                });
            }
            ui.separator();
            ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
                let confirm = if matches!(self.action, Action::Archive(..)) {
                    RichText::new(self.label)
                } else {
                    RichText::new(self.label).color(ui.visuals().error_fg_color)
                };
                if ui.button(confirm).clicked() {
                    Some(true)
                } else if ui.button("取消").clicked() {
                    Some(false)
                } else {
                    None
                }
            })
            .inner
        });
        if modal.should_close() {
            Some(false)
        } else {
            modal.inner
        }
    }
}
