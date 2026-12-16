use std::path::Path;

use anyhow::Result;
use chrono::{Datelike, Local, NaiveDate};
use eframe::egui;
use egui_extras::{Column, TableBuilder};
use rust_xlsxwriter::{Format, Workbook};

use crate::amount::format_cents;
use crate::branding;
use crate::calendar::date_picker;
use crate::store::{PurchaseEntry, Store};

const DATE_FORMAT: &str = "%Y-%m-%d";
const SHEET_NAME: &str = "财务统计";
const HEADINGS: [&str; 5] = ["账号 / 网站", "类型", "购买日期", "购买金额", "状态"];

#[derive(Default)]
pub(crate) struct Finance {
    initialized: bool,
    needs_reload: bool,
    from: Option<NaiveDate>,
    through: Option<NaiveDate>,
    rows: Vec<PurchaseEntry>,
    summary: String,
    error: Option<&'static str>,
}

impl Finance {
    pub(crate) fn invalidate(&mut self) {
        self.needs_reload = true;
    }

    pub(crate) fn show(&mut self, ui: &mut egui::Ui, store: &Store) {
        if !self.initialized {
            let today = Local::now().date_naive();
            self.from = today.with_day(1);
            self.through = Some(today);
            self.initialized = true;
            self.invalidate();
        }

        ui.horizontal_wrapped(|ui| {
            let from_changed = ui
                .horizontal(|ui| {
                    ui.label("开始日期");
                    date_picker(ui, "finance-from", &mut self.from)
                })
                .inner;
            let through_changed = ui
                .horizontal(|ui| {
                    ui.label("结束日期");
                    date_picker(ui, "finance-through", &mut self.through)
                })
                .inner;
            if self.needs_reload || from_changed || through_changed {
                self.reload(store);
            }

            if ui
                .add_enabled(!self.rows.is_empty(), egui::Button::new("导出 Excel"))
                .clicked()
            {
                self.error = None;
                if self.export().is_err() {
                    self.error =
                        Some("无法保存 Excel 文件，请检查路径权限，或关闭已打开的同名文件");
                }
            }
        });

        if !self.summary.is_empty() {
            ui.strong(&self.summary);
        }
        branding::hint(
            ui,
            "筛选包含起止日期。清除两端日期后，也会显示未填写购买日期的记录",
        );
        if let Some(error) = self.error {
            ui.colored_label(ui.visuals().error_fg_color, error);
        }

        ui.separator();
        self.show_table(ui);
    }

    fn reload(&mut self, store: &Store) {
        self.needs_reload = false;
        self.error = None;
        let result = match (self.from, self.through) {
            (Some(from), Some(through)) if from > through => Err("开始日期不能晚于结束日期"),
            _ => store
                .purchases(self.from, self.through)
                .map_err(|_| "无法读取购买记录"),
        };
        match result {
            Ok(rows) => {
                let total: i128 = rows
                    .iter()
                    .filter_map(|row| row.purchase.cents)
                    .map(i128::from)
                    .sum();
                self.summary = format!(
                    "共 {} 条购买记录    合计 {}",
                    rows.len(),
                    format_cents(total)
                );
                self.rows = rows;
            }
            Err(error) => {
                self.rows.clear();
                self.summary.clear();
                self.error = Some(error);
            }
        }
    }

    fn show_table(&self, ui: &mut egui::Ui) {
        let row_height = ui.text_style_height(&egui::TextStyle::Body) + 10.0;
        let max_height =
            (ui.available_height() - row_height - ui.spacing().item_spacing.y).max(0.0);
        TableBuilder::new(ui)
            .id_salt("finance-purchases")
            .striped(true)
            .min_scrolled_height(0.0)
            .max_scroll_height(max_height)
            .auto_shrink([false, false])
            .cell_layout(egui::Layout::left_to_right(egui::Align::Center))
            .column(Column::remainder().clip(true))
            .column(Column::exact(66.0))
            .column(Column::exact(96.0))
            .column(Column::exact(116.0).clip(true))
            .column(Column::exact(60.0))
            .header(row_height, |mut header| {
                for (column, heading) in HEADINGS.into_iter().enumerate() {
                    header.col(|ui| {
                        if column == 3 {
                            ui.with_layout(
                                egui::Layout::right_to_left(egui::Align::Center),
                                |ui| {
                                    ui.strong("金额");
                                },
                            );
                        } else {
                            ui.strong(heading);
                        }
                    });
                }
            })
            .body(|mut body| {
                if self.rows.is_empty() && self.error.is_none() {
                    body.ui_mut().vertical_centered(|ui| {
                        ui.weak("没有符合条件的购买记录");
                    });
                }
                body.rows(row_height, self.rows.len(), |mut row| {
                    let entry = &self.rows[row.index()];
                    row.col(|ui| {
                        ui.add(egui::Label::new(entry.account.name.as_str()).truncate());
                    });
                    row.col(|ui| {
                        ui.label(entry.account.kind.label());
                    });
                    row.col(|ui| {
                        if let Some(date) = entry.purchase.date {
                            ui.label(date.format(DATE_FORMAT).to_string());
                        } else {
                            ui.label("—");
                        }
                    });
                    row.col(|ui| {
                        ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
                            if let Some(cents) = entry.purchase.cents {
                                ui.add(
                                    egui::Label::new(format_cents(i128::from(cents))).truncate(),
                                );
                            } else {
                                ui.label("—");
                            }
                        });
                    });
                    row.col(|ui| {
                        ui.label(status(entry));
                    });
                });
            });
    }

    fn export(&self) -> Result<()> {
        let today = Local::now().date_naive();
        let path = rfd::FileDialog::new()
            .set_title("导出财务统计")
            .set_file_name(format!("GPTAM-财务统计-{}.xlsx", today.format(DATE_FORMAT)))
            .add_filter("Excel 工作簿", &["xlsx"])
            .save_file();
        if let Some(path) = path {
            write_workbook(&path, &self.rows)?;
        }
        Ok(())
    }
}

fn status(entry: &PurchaseEntry) -> &'static str {
    if entry.archived {
        "已归档"
    } else {
        "正常"
    }
}

fn write_workbook(path: &Path, rows: &[PurchaseEntry]) -> Result<()> {
    let mut workbook = Workbook::new();
    let sheet = workbook.add_worksheet().set_name(SHEET_NAME)?;
    let header_format = Format::new().set_bold();
    let date_format = Format::new().set_num_format("yyyy-mm-dd");
    let amount_format = Format::new().set_num_format("0.00");
    for (column, (heading, width)) in HEADINGS.into_iter().zip([34, 14, 15, 20, 12]).enumerate() {
        let column = column as u16;
        sheet.set_column_width(column, width)?;
        sheet.write_string_with_format(0, column, heading, &header_format)?;
    }
    sheet.set_freeze_panes(1, 0)?;

    for (index, entry) in rows.iter().enumerate() {
        let row = u32::try_from(index + 1)?;
        sheet.write_string(row, 0, entry.account.name.as_str())?;
        sheet.write_string(row, 1, entry.account.kind.label())?;
        if let Some(date) = entry.purchase.date {
            if (1900..=9999).contains(&date.year()) {
                sheet.write_datetime_with_format(row, 2, date, &date_format)?;
            } else {
                sheet.write_string(row, 2, date.format(DATE_FORMAT).to_string())?;
            }
        }
        if let Some(cents) = entry.purchase.cents {
            sheet.write_number_with_format(row, 3, cents as f64 / 100.0, &amount_format)?;
        }
        sheet.write_string(row, 4, status(entry))?;
    }

    workbook.save(path)?;
    Ok(())
}
