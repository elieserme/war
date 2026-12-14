-- The API connects as decisao, an ordinary role that owns its database; the migrations run
-- as it too
create role decisao login password 'decisao' nosuperuser;
create database decisao owner decisao;
