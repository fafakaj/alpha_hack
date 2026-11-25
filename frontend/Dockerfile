FROM node:24.21.0-alpine AS build
# Не /app: Vite путает корень с папкой app/ кабинета клиента
WORKDIR /web
COPY package.json package-lock.json ./
RUN npm ci --no-audit --no-fund
COPY . .
# Пароль демо-компаний для автовхода — тот же, что у API (CLIENT_DEMO_PASSWORD в .env)
ARG VITE_CLIENT_DEMO_PASSWORD=alfa-demo
# Демо-панель в кабинетах и адреса входов, между которыми она переводит
ARG VITE_DEMO=true
ARG VITE_BANK_URL=
ARG VITE_PUBLIC_URL=
ENV VITE_CLIENT_DEMO_PASSWORD=$VITE_CLIENT_DEMO_PASSWORD VITE_DEMO=$VITE_DEMO VITE_BANK_URL=$VITE_BANK_URL VITE_PUBLIC_URL=$VITE_PUBLIC_URL
RUN npm run build

# nginx без root: слушает 8080, pid и временные файлы — в /tmp (в compose — tmpfs при read_only)
FROM nginxinc/nginx-unprivileged:1.30.6-alpine AS gateway
COPY gateway/http.conf /etc/nginx/conf.d/00-http.conf
COPY gateway/api.conf gateway/headers.conf gateway/listen.conf /etc/nginx/gateway/
EXPOSE 8080

# Публичный вход: лендинг, кабинеты клиента и агента. Кода бэк-офиса в образе нет
FROM gateway AS gateway-public
COPY gateway/public.conf /etc/nginx/conf.d/default.conf
COPY --from=build /web/dist/public /usr/share/nginx/html

# Банковский вход: только бэк-офис
FROM gateway AS gateway-bank
COPY gateway/bank.conf /etc/nginx/conf.d/default.conf
COPY --from=build /web/dist/bank /usr/share/nginx/html
