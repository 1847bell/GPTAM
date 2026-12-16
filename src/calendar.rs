use chrono::{Datelike, Duration, Local, Months, NaiveDate};
use eframe::egui::{self, Button, Popup, PopupCloseBehavior};
use std::hash::Hash;

pub(crate) fn date_picker(ui: &mut egui::Ui, id: impl Hash, date: &mut Option<NaiveDate>) -> bool {
    let id = ui.make_persistent_id(id);
    let today = Local::now().date_naive();
    let first = date.unwrap_or(today).with_day(1).unwrap();
    let previous = *date;
    let response = ui
        .allocate_ui_with_layout(
            egui::vec2(116.0, 26.0),
            egui::Layout::left_to_right(egui::Align::Center),
            |ui| {
                ui.add_sized(
                    [116.0, 26.0],
                    Button::new(
                        date.map_or_else(|| "选择日期 ▼".to_owned(), |day| format!("{day} ▼")),
                    ),
                )
            },
        )
        .inner;
    if response.clicked() {
        ui.data_mut(|data| data.insert_temp(id, first));
    }
    Popup::from_toggle_button_response(&response)
        .close_behavior(PopupCloseBehavior::CloseOnClickOutside)
        .show(|popup_ui| {
            // Keep the popup above the editor's modal layer during its repaints.
            popup_ui
                .ctx()
                .set_sublayer(response.layer_id, popup_ui.layer_id());
            let ui = popup_ui;
            let mut month = ui
                .data(|data| data.get_temp::<NaiveDate>(id))
                .unwrap_or(first);
            ui.horizontal(|ui| {
                if ui
                    .add_enabled(month.year() > 1 || month.month() > 1, Button::new("‹"))
                    .on_hover_text("上个月")
                    .clicked()
                {
                    month = month.checked_sub_months(Months::new(1)).unwrap();
                }
                let mut year = month.year();
                if ui
                    .add(
                        egui::DragValue::new(&mut year)
                            .range(1..=9999)
                            .suffix(" 年"),
                    )
                    .changed()
                {
                    month = month.with_year(year).unwrap();
                }
                let mut selected_month = month.month();
                if ui
                    .add(
                        egui::DragValue::new(&mut selected_month)
                            .range(1..=12)
                            .suffix(" 月"),
                    )
                    .changed()
                {
                    month = month.with_month(selected_month).unwrap();
                }
                if ui
                    .add_enabled(month.year() < 9999 || month.month() < 12, Button::new("›"))
                    .on_hover_text("下个月")
                    .clicked()
                {
                    month = month.checked_add_months(Months::new(1)).unwrap();
                }
            });
            ui.data_mut(|data| data.insert_temp(id, month));
            ui.separator();
            let offset = i64::from(month.weekday().num_days_from_monday());
            egui::Grid::new("days")
                .min_col_width(28.0)
                .spacing([2.0, 2.0])
                .show(ui, |ui| {
                    for name in ["一", "二", "三", "四", "五", "六", "日"] {
                        ui.allocate_ui_with_layout(
                            egui::vec2(28.0, 20.0),
                            egui::Layout::centered_and_justified(egui::Direction::LeftToRight),
                            |ui| {
                                ui.weak(name);
                            },
                        );
                    }
                    ui.end_row();
                    for row in 0..6 {
                        for col in 0..7 {
                            let day = month + Duration::days(row * 7 + col - offset);
                            if day.month() == month.month() {
                                let label = egui::RichText::new(day.day().to_string());
                                let label = if day == today {
                                    label.underline()
                                } else {
                                    label
                                };
                                if ui
                                    .add_sized(
                                        [28.0, 25.0],
                                        Button::selectable(*date == Some(day), label),
                                    )
                                    .clicked()
                                {
                                    *date = Some(day);
                                    ui.close();
                                }
                            } else {
                                ui.allocate_space(egui::vec2(28.0, 25.0));
                            }
                        }
                        ui.end_row();
                    }
                });
            ui.separator();
            ui.horizontal(|ui| {
                if ui.button("今天").clicked() {
                    *date = Some(today);
                    ui.close();
                }
                if ui
                    .add_enabled(date.is_some(), Button::new("清除"))
                    .clicked()
                {
                    *date = None;
                    ui.close();
                }
            });
        });
    previous != *date
}
