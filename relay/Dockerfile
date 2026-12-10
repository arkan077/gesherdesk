FROM node:22-alpine
WORKDIR /app
COPY package.json ./
RUN npm install --omit=dev
COPY server.js ./
ENV PORT=8080 DATA_FILE=/data/ids.json
VOLUME /data
EXPOSE 8080
CMD ["node", "server.js"]
