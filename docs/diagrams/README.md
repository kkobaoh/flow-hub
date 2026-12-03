# 図

今の構造から描いた図です（Mermaid）。コードや仕様を変えて図と合わなくなったら、図も直します。

| ファイル | 中身 |
|---|---|
| [domain-rules.md](domain-rules.md) | ドメインの決まりの図（登場するもの、消耗品の分け方と運び方、所在、届ける・回収するの判断、プレートの置き場所の移り変わり、プレート搬送のやり取り、ステーションの中、AGV の選び方、段取り替え、ID の照合）。domain.md を図にしたもの |
| [usecase.md](usecase.md) | ユースケース図（ロールごとの人のアクターと、AGV・装置・ステーション・上位システム） |
| [domain-model.md](domain-model.md) | ドメインモデル図（コンテキストごとの主な概念と、そのつながり） |
| [object.md](object.md) | オブジェクト図（初期データで起動し、消耗品を届けている瞬間） |
| [system-architecture.md](system-architecture.md) | システム構成図（利用者・現場・サーバー・DB と、サーバーの中のプロジェクトとスキーマ） |

- コンテキストの間の依存の向きは CLAUDE.md の図、開発のときのつながり（Vite、E2E、統合テスト）は docs/development.md の図にあります。
