-- Keep no SQL text, identifiers or client addresses in the output.
select case when query ilike '%update document_sequence%' then 'number'
            when query ilike '%stock_balance%' then 'balance'
            when query ilike '%cash_session%' then 'cash'
            else 'other' end as phase, wait_event
from pg_stat_activity
where datname=current_database() and usename='core_app' and wait_event_type='Lock';
\watch 0.05
