/**
 * The template's period calendar (react-native-calendars): the first tap is the start, the second
 * the end, and onClose gets both. In Portuguese, like the app.
 */
import React, {useCallback, useState} from 'react';
import dayjs from 'dayjs';
import {Calendar as RNCalendar, DateData, LocaleConfig} from 'react-native-calendars';

import {useTheme} from '../hooks/';
import {ICalendar} from '../constants/types';
import ptBR from '../constants/translations/pt-BR.json';

LocaleConfig.locales['pt-BR'] = {
  ...ptBR.dates,
} as (typeof LocaleConfig.locales)[string];
LocaleConfig.defaultLocale = 'pt-BR';

type Period = {start?: number; end?: number};

/** The marked dates of a period: the start, then each day up to the end. */
function markDates(period: Period | undefined, color: string) {
  const days = period?.start && period.end ? dayjs(period.end).diff(dayjs(period.start), 'days') : 0;
  const marked: Record<string, {startingDay?: boolean; endingDay?: boolean; color: string}> = {};
  if (!period?.start) return marked;
  marked[dayjs(period.start).format('YYYY-MM-DD')] = {startingDay: true, color};
  for (let i = 1; i <= days; i++) {
    marked[dayjs(period.start).add(i, 'day').format('YYYY-MM-DD')] = {startingDay: false, endingDay: i === days, color};
  }
  return marked;
}

const Calendar = ({onClose, ...props}: ICalendar) => {
  const {colors, fonts} = useTheme();
  const color = String(colors.primary);
  const [period, setPeriod] = useState<Period>({start: 0, end: 0});
  const [dates, setDates] = useState(() => markDates(props.calendar, color));

  // A new period from the parent replaces the marks (React's "state from props" pattern)
  const [shown, setShown] = useState(props.calendar);
  if (shown !== props.calendar) {
    setShown(props.calendar);
    setDates(markDates(props.calendar, color));
  }

  const handleCalendar = useCallback(
    (value: DateData) => {
      // No start, or a full period: a new start; otherwise the end
      const next: Period =
        !period.start || (period.start && period.end) ? {start: value.timestamp, end: 0} : {start: period.start, end: value.timestamp};
      setPeriod(next);
      setDates(markDates(next, color));
      if (next.start && next.end) onClose?.(next);
    },
    [period, color, onClose],
  );

  return (
    <RNCalendar
      firstDay={1}
      markingType="period"
      markedDates={dates}
      current={dayjs().format('YYYY-MM-DD')}
      minDate={dayjs().format('YYYY-MM-DD')}
      onDayPress={handleCalendar}
      theme={{
        backgroundColor: 'transparent',
        calendarBackground: 'transparent',
        textSectionTitleColor: String(colors.white),
        arrowColor: String(colors.white),
        monthTextColor: String(colors.white),
        dayTextColor: String(colors.white),
        todayTextColor: String(colors.white),
        textDisabledColor: String(colors.gray),
        selectedDayTextColor: String(colors.white),
        selectedDayBackgroundColor: color,
        textDayFontFamily: fonts.text,
        textMonthFontFamily: fonts.text,
        textDayHeaderFontFamily: fonts.text,
      }}
      {...props}
    />
  );
};

export default Calendar;
