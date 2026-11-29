# واجهة API. البناء: docker build -t nibras-api .
# لا أسرار هنا: تُمرَّر كلها كمتغيرات بيئة وقت التشغيل (انظر env.example).
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props Nibras.slnx ./
COPY src/Nibras.Domain/*.csproj src/Nibras.Domain/
COPY src/Nibras.Application/*.csproj src/Nibras.Application/
COPY src/Nibras.Infrastructure/*.csproj src/Nibras.Infrastructure/
COPY src/Nibras.Api/*.csproj src/Nibras.Api/
RUN dotnet restore src/Nibras.Api/Nibras.Api.csproj
COPY src/ src/
RUN dotnet publish src/Nibras.Api/Nibras.Api.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS run
WORKDIR /app
COPY --from=build /app .
# مستخدم غير جذري (الصورة الرسمية تحوي المستخدم app)
USER app
ENV ASPNETCORE_ENVIRONMENT=Production \
    ASPNETCORE_URLS=http://+:8080 \
    Proxy__TrustForwardedHeaders=true
EXPOSE 8080
# ملاحظة: /health يعيد 200 عند السلامة. الفحص يتم من المنسّق (Kubernetes/Compose/Azure) لا من داخل الصورة.
ENTRYPOINT ["dotnet", "Nibras.Api.dll"]
