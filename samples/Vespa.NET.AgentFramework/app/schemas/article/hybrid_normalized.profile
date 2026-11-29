rank-profile hybrid_normalized inherits vector_search {
    inputs {
        query(vector_weight) double: 0.5
        query(title_weight) double: 1
    }
    function lexical_score() { expression: query(title_weight) * bm25(title) + bm25(body) }
    function semantic_distance() { expression: distance(field, embedding) }
    # Vespa's missing-embedding distance lies outside the angular range.
    # Leave room for rounding at pi.
    function has_semantic_score() { expression: semantic_distance <= 3.141592653589793 + 1e-12 }
    function semantic_score() { expression: if(has_semantic_score, cos(semantic_distance), -1) }
    # Keep missing embeddings below valid cosine scores, including -1, in reciprocal rank.
    function rrf_semantic_score() { expression: if(has_semantic_score, semantic_score, -2) }
    first-phase { expression: log(1 + lexical_score) + closeness(field, embedding) }
    global-phase {
        expression: (1-query(vector_weight)) * normalize_linear(lexical_score) + query(vector_weight) * has_semantic_score * normalize_linear(semantic_score)
        rerank-count: 200
    }
    match-features: lexical_score semantic_score has_semantic_score
}
