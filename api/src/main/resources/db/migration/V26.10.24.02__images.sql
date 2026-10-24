-- Storage keys of the company logo and the user avatar (02 §9.2, 03). Audited like the
-- rest of the record, so a restore or the history shows the image of the time.
alter table company add column logo_path varchar(255);
alter table company_rev add column logo_path varchar(255);

alter table custom_user add column avatar_path varchar(255);
alter table custom_user_rev add column avatar_path varchar(255);
