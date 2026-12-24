# Build context is this directory. The Angular application has no server-side dependency on the
# rest of the repository - it talks to the API over HTTP like any other client.
FROM node:22-alpine AS build
WORKDIR /source

# Dependencies first, so editing a component does not reinstall node_modules.
COPY package.json package-lock.json ./
RUN npm ci --no-audit --no-fund

COPY . .
RUN npm run build

FROM nginx:1.29-alpine AS runtime

# The default nginx image writes its pid and caches as root. This configuration keeps everything
# under paths the unprivileged nginx user already owns.
COPY nginx.conf /etc/nginx/conf.d/default.conf
COPY --from=build /source/dist/chatbot-web/browser /usr/share/nginx/html

EXPOSE 8080

HEALTHCHECK --interval=15s --timeout=3s --start-period=5s --retries=3 \
    CMD wget --quiet --tries=1 --spider http://127.0.0.1:8080/ || exit 1
