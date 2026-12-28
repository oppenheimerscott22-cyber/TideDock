begin;
create table public.tide_private_tickets(
_id text primary key, owner text not null, day text not null, area text not null, title text not null, details text not null,steps text not null,version text not null,created bigint not null,status text not null default '待受理',answer text not null default ''
);
alter table public.tide_private_tickets enable row level security;
revoke all on public.tide_private_tickets from public,anon,authenticated;
grant select,insert on public.tide_private_tickets to service_role;
create index tide_tickets_lookup on public.tide_private_tickets(owner,created desc);
commit;
